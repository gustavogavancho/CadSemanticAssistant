using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// A pure Application pre-commit gate. This is NOT a DWG transaction.
/// The host MUST obtain 'latest' from the same document transaction that will
/// append the blocks, and MUST only call this gate after explicit user consent.
/// </summary>
public enum CadInsertionGateStatus
{
    Ready,
    CaptureBlocked,
    StaleDrawing,
    ConfirmationRejected,
    SemanticRejected
}

public sealed class CadInsertionGateResult2D
{
    public required CadInsertionGateStatus Status { get; init; }
    public required string Code { get; init; }
    public required string Explanation { get; init; }
    public IReadOnlyList<CadBlockPlacement2D> Proposed { get; init; } = [];
    public bool CanCommit => Status == CadInsertionGateStatus.Ready;
}

public sealed class CadDrawingInsertionApprovalGate2D
{
    private readonly InteractiveConstraintResolutionService _interaction;
    private readonly BlockInsertionSemanticValidator _semantics;
    private readonly IBlockCatalogProvider _catalogProvider;

    public CadDrawingInsertionApprovalGate2D(IBlockCatalogProvider catalogProvider)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _interaction = new InteractiveConstraintResolutionService(_catalogProvider);
        _semantics = new BlockInsertionSemanticValidator(_catalogProvider);
    }

    /// <summary>
    /// Suggest collision-free codes from the existing snapshot; suggestions are NOT
    /// reservations. Codes are checked again by the semantic validator at commit time.
    /// </summary>
    public IReadOnlyList<string> SuggestInstanceCodes(CadDrawingGeometryContext2D snapshot,
        string blockName, int quantity)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!snapshot.IsSafeForGeometryPlanning || quantity is < 1 or > 20)
        {
            throw new ArgumentException("Only safe snapshots and quantities 1..20 are supported.");
        }
        CatalogBlockDefinition? block = _catalogProvider.GetCatalog().FindByBlockName(blockName);
        if (block is null || !block.InsertionEnabled)
        {
            throw new ArgumentException("Unknown or disabled catalog model.", nameof(blockName));
        }
        string prefix = block.SemanticType switch
        {
            "Rack" => "RK",
            "Machine" => "MX",
            "Complement" => "CP",
            _ => "CD"
        };
        string identityAttribute = _catalogProvider.GetCatalog().InstanceIdentity.Attribute;
        HashSet<string> occupied = new(StringComparer.OrdinalIgnoreCase);
        foreach (CadGeometryBlockContext2D existing in snapshot.Blocks)
        {
            if (existing.Attributes.TryGetValue(identityAttribute, out string? value) &&
                !string.IsNullOrWhiteSpace(value))
            {
                occupied.Add(value.Trim());
            }
        }
        List<string> result = new(quantity);
        for (int i = 1; i <= 999 && result.Count < quantity; i++)
        {
            string candidate = $"{prefix}-{i:D3}";
            if (occupied.Add(candidate))
            {
                result.Add(candidate);
            }
        }
        if (result.Count != quantity)
        {
            throw new InvalidOperationException("No unused three-digit INSTANCE_CODE remains for this model type.");
        }
        return result.AsReadOnly();
    }

    /// <summary>
    /// Caller supplies attributes PER provisional placement key, as reviewed by user.
    /// The original and latest snapshots include all recognized model-space blocks.
    /// The selected original reference must be preserved during the fresh capture.
    /// </summary>
    public CadInsertionGateResult2D Authorize(
        CadDrawingGeometryContext2D initial,
        CadDrawingGeometryContext2D latest,
        InteractiveConstraintResolutionSession selectedSession,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> attributesByProposalKey,
        bool explicitlyConfirmed)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(latest);
        ArgumentNullException.ThrowIfNull(selectedSession);
        ArgumentNullException.ThrowIfNull(attributesByProposalKey);

        if (!initial.IsSafeForGeometryPlanning || !latest.IsSafeForGeometryPlanning)
        {
            return Reject(CadInsertionGateStatus.CaptureBlocked, "INS-001",
                "Capture contains unmodeled geometry, invalid units or another CAP issue.");
        }
        if (!SameSnapshot(initial, latest))
        {
            return Reject(CadInsertionGateStatus.StaleDrawing, "INS-002",
                "Drawing, attributes, selected reference or placements changed since review; replan.");
        }
        if (!explicitlyConfirmed || selectedSession.Stage != ConstraintResolutionStage.AwaitingConfirmation)
        {
            return Reject(CadInsertionGateStatus.ConfirmationRejected, "INS-003",
                "The user must first select an option and then explicitly confirm it.");
        }

        RelativePlacementPlanRequest original = selectedSession.OriginalRequest;
        RelativePlacementPlanRequest fresh = new()
        {
            Existing = latest.Existing.ToArray(),
            Proposed = original.Proposed.ToArray(),
            SelectedExistingKeys = latest.SelectedExistingKeys.ToArray(),
            Specification = original.Specification,
            AbsoluteOriginMm = original.AbsoluteOriginMm,
            AbsoluteBatchDirection = original.AbsoluteBatchDirection,
            DefaultReferenceGapMm = original.DefaultReferenceGapMm,
            DefaultInterBlockGapMm = original.DefaultInterBlockGapMm
        };

        ConstraintResolutionConfirmationResult receipt;
        try
        {
            receipt = _interaction.Confirm(selectedSession, selectedSession.Revision, fresh, true);
        }
        catch (InvalidOperationException exception)
        {
            return Reject(CadInsertionGateStatus.ConfirmationRejected, "INS-003", exception.Message);
        }
        if (!receipt.CanProceedToTransactionalRecheck)
        {
            CadInsertionGateStatus failure = receipt.Status == ConstraintResolutionConfirmationStatus.StaleContext
                ? CadInsertionGateStatus.StaleDrawing
                : CadInsertionGateStatus.ConfirmationRejected;
            return Reject(failure, receipt.IssueCode, receipt.Message);
        }
        if (receipt.Proposed.Count is < 1 or > 20 ||
            receipt.Proposed.Count != attributesByProposalKey.Count ||
            receipt.Proposed.Select(value => value.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != receipt.Proposed.Count)
        {
            return Reject(CadInsertionGateStatus.SemanticRejected, "INS-004",
                "Expected exactly one attribute set for each distinct proposed block.");
        }

        List<BlockInsertionDraft> drafts = new(receipt.Proposed.Count);
        foreach (CadBlockPlacement2D item in receipt.Proposed)
        {
            if (!attributesByProposalKey.TryGetValue(item.Key, out IReadOnlyDictionary<string, string?>? attributes) ||
                attributes is null)
            {
                return Reject(CadInsertionGateStatus.SemanticRejected, "INS-004",
                    "A proposed block is missing its attribute values.");
            }
            drafts.Add(new BlockInsertionDraft
            {
                BlockName = item.BlockName,
                Attributes = attributes
            });
        }
        BlockInsertionBatch batch = new()
        {
            Proposed = drafts.AsReadOnly(),
            Existing = latest.Blocks.Select(value => new ExistingBlockSnapshot
            {
                BlockName = value.Placement.BlockName,
                Attributes = value.Attributes
            }).ToArray()
        };
        SemanticValidationResult semantic = _semantics.Validate(batch);
        if (!semantic.IsValid)
        {
            return Reject(CadInsertionGateStatus.SemanticRejected, "INS-004",
                string.Join(" | ", semantic.Issues.Take(6).Select(value => $"{value.RuleCode}: {value.Message}")));
        }
        return new CadInsertionGateResult2D
        {
            Status = CadInsertionGateStatus.Ready,
            Code = "INS-200",
            Explanation = "Confirmed candidate, unchanged drawing, valid geometry and semantic attributes. " +
                "AutoCAD writer must still validate definitions within its transaction.",
            Proposed = receipt.Proposed
        };
    }

    private static CadInsertionGateResult2D Reject(CadInsertionGateStatus status, string code, string message) =>
        new() { Status = status, Code = code, Explanation = message };

    private static bool SameSnapshot(CadDrawingGeometryContext2D a, CadDrawingGeometryContext2D b)
    {
        if (!string.Equals(a.DrawingToken, b.DrawingToken, StringComparison.Ordinal) ||
            !string.Equals(a.DrawingName, b.DrawingName, StringComparison.Ordinal) ||
            a.Blocks.Count != b.Blocks.Count ||
            !a.SelectedExistingKeys.OrderBy(value => value, StringComparer.OrdinalIgnoreCase)
                .SequenceEqual(b.SelectedExistingKeys.OrderBy(value => value, StringComparer.OrdinalIgnoreCase),
                    StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }
        CadGeometryBlockContext2D[] aBlocks = a.Blocks.OrderBy(value => value.Placement.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        CadGeometryBlockContext2D[] bBlocks = b.Blocks.OrderBy(value => value.Placement.Key, StringComparer.OrdinalIgnoreCase).ToArray();
        for (int index = 0; index < aBlocks.Length; index++)
        {
            CadGeometryBlockContext2D left = aBlocks[index];
            CadGeometryBlockContext2D right = bBlocks[index];
            if (!string.Equals(left.Placement.Key, right.Placement.Key, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(left.Placement.BlockName, right.Placement.BlockName, StringComparison.OrdinalIgnoreCase) ||
                left.Placement.Pose != right.Placement.Pose ||
                !string.Equals(left.Layer, right.Layer, StringComparison.Ordinal) ||
                left.Attributes.Count != right.Attributes.Count)
            {
                return false;
            }
            foreach (KeyValuePair<string, string?> pair in left.Attributes)
            {
                if (!right.Attributes.TryGetValue(pair.Key, out string? value) ||
                    !string.Equals(pair.Value, value, StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }
        return true;
    }
}
