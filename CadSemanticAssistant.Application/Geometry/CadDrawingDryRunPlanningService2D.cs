using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// CAD-independent input for planning over an already normalized drawing capture.
/// Selection is NEVER supplied here: it comes exclusively from the captured drawing.
/// No placement represented by this type is an executable DWG operation.
/// </summary>
public sealed class CadDrawingDryRunPlacementInput2D
{
    public string BlockName { get; init; } = string.Empty;
    public int Quantity { get; init; } = 1;
    public double RotationRadians { get; init; }
    public PlacementReference Reference { get; init; } = PlacementReference.SelectedEntity;
    public RelativeDirection Direction { get; init; } = RelativeDirection.Right;
    public string? ReferenceInstanceCode { get; init; }
    public CadPoint2D? AbsoluteOriginMm { get; init; }
    public RelativeDirection AbsoluteBatchDirection { get; init; } = RelativeDirection.None;
    public double ReferenceGapMm { get; init; } = 500;
    public double InterBlockGapMm { get; init; } = 500;
    public double MinimumClearanceMm { get; init; }
    public GeometryAlternativeSearchOptions? SearchOptions { get; init; }
}

public enum CadDrawingDryRunStatus
{
    CaptureBlocked,
    InputRejected,
    Prepared
}

/// <summary>
/// Read-only preview result. "Prepared" means that planning was evaluated, NOT that
/// a collision-free plan exists or that the user approved insertion.
/// </summary>
public sealed class CadDrawingDryRunResult2D
{
    public required CadDrawingDryRunStatus Status { get; init; }
    public required string DrawingToken { get; init; }
    public IReadOnlyList<CadGeometryCaptureIssue2D> Issues { get; init; } = [];
    public RelativePlacementPlanRequest? Request { get; init; }
    public RelativePlacementPlanResult? Plan { get; init; }
    public InteractiveConstraintResolutionSession? NegotiationSession { get; init; }
    public bool HasPreviewableOptions => NegotiationSession?.Options.Count > 0;
}

/// <summary>
/// v1.6/A2 boundary: connects the v1.6/A1 normalized drawing, the v1.4 planner
/// and the v1.5 negotiation preview in pure Application code. The normalizer
/// MUST run first. Any CAP issue stops the workflow (no partial obstacle lists).
/// Never talks to Autodesk, OpenAI, the filesystem or a DWG transaction.
/// </summary>
public sealed class CadDrawingDryRunPlanningService2D
{
    private const int MaximumPreviewQuantity = 20;
    private readonly RelativePlacementPlanner2D _planner;
    private readonly InteractiveConstraintResolutionService _interaction;

    public CadDrawingDryRunPlanningService2D(IBlockCatalogProvider catalogProvider)
    {
        ArgumentNullException.ThrowIfNull(catalogProvider);
        _planner = new RelativePlacementPlanner2D(catalogProvider);
        _interaction = new InteractiveConstraintResolutionService(catalogProvider);
    }

    public CadDrawingDryRunResult2D Prepare(string sessionId,
        CadDrawingGeometryContext2D snapshot, CadDrawingDryRunPlacementInput2D input)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(input);

        // The input is a CAP-normalized snapshot; a blocked context may omit
        // obstacles and must NEVER be passed into a geometric solver.
        if (snapshot.Issues is null || snapshot.Issues.Count > 0)
        {
            IReadOnlyList<CadGeometryCaptureIssue2D> captureIssues = snapshot.Issues is null
                ? new[] { new CadGeometryCaptureIssue2D("DRY-002", "Missing capture issues collection.") }
                : snapshot.Issues;
            return Blocked(snapshot.DrawingToken, captureIssues);
        }

        if (!IsConsistentNormalizedSnapshot(snapshot))
        {
            return Blocked(snapshot.DrawingToken,
                [new CadGeometryCaptureIssue2D("DRY-002",
                    "The normalized drawing is inconsistent: block identities or selection do not match its existing geometry.")]);
        }

        if (string.IsNullOrWhiteSpace(sessionId) || string.IsNullOrWhiteSpace(input.BlockName) ||
            input.Quantity is < 1 or > MaximumPreviewQuantity ||
            !double.IsFinite(input.RotationRadians) ||
            !ValidGap(input.ReferenceGapMm) || !ValidGap(input.InterBlockGapMm) ||
            !ValidGap(input.MinimumClearanceMm))
        {
            return new CadDrawingDryRunResult2D
            {
                Status = CadDrawingDryRunStatus.InputRejected,
                DrawingToken = snapshot.DrawingToken,
                Issues = [new CadGeometryCaptureIssue2D("DRY-001",
                    "Provide a session ID, a model, quantity 1..20, finite rotation and nonnegative finite gaps in millimetres.")]
            };
        }

        // Unambiguous, drawing-scoped provisional IDs; no artificial INSTANCE_CODE.
        HashSet<string> occupied = snapshot.Existing.Select(item => item.Placement.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<ProposedGeometryItem2D> proposed = new(input.Quantity);
        for (int index = 1; index <= input.Quantity; index++)
        {
            string candidate = $"{snapshot.DrawingToken}:CSA-PREVIEW-{index:D3}";
            while (!occupied.Add(candidate))
            {
                candidate += "-NEXT";
            }
            proposed.Add(new ProposedGeometryItem2D
            {
                Key = candidate,
                BlockName = input.BlockName.Trim(),
                RotationRadians = input.RotationRadians
            });
        }

        PlacementSpecification specification = new()
        {
            Reference = input.Reference,
            Direction = input.Direction,
            ReferenceInstanceCode = input.ReferenceInstanceCode,
            InterBlockSpacingMm = input.Quantity > 1 ? input.InterBlockGapMm : null,
            MinimumClearanceMm = input.MinimumClearanceMm
        };

        RelativePlacementPlanRequest request = new()
        {
            Existing = snapshot.Existing.ToArray(),
            Proposed = proposed.AsReadOnly(),
            SelectedExistingKeys = snapshot.SelectedExistingKeys.ToArray(),
            Specification = specification,
            AbsoluteOriginMm = input.AbsoluteOriginMm,
            AbsoluteBatchDirection = input.AbsoluteBatchDirection,
            DefaultReferenceGapMm = input.ReferenceGapMm,
            DefaultInterBlockGapMm = input.InterBlockGapMm
        };

        RelativePlacementPlanResult plan = _planner.Plan(request);
        InteractiveConstraintResolutionSession interaction = _interaction.Start(
            sessionId, request, input.SearchOptions);
        return new CadDrawingDryRunResult2D
        {
            Status = CadDrawingDryRunStatus.Prepared,
            DrawingToken = snapshot.DrawingToken,
            Request = request,
            Plan = plan,
            NegotiationSession = interaction
        };
    }

    private static bool IsConsistentNormalizedSnapshot(CadDrawingGeometryContext2D snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.DrawingToken) || snapshot.Existing is null ||
            snapshot.Blocks is null || snapshot.SelectedExistingKeys is null ||
            snapshot.Blocks.Count != snapshot.Existing.Count)
        {
            return false;
        }

        Dictionary<string, CadBlockPlacement2D> existingByKey = new(StringComparer.OrdinalIgnoreCase);
        foreach (ExistingGeometryReference2D item in snapshot.Existing)
        {
            if (item?.Placement is null || string.IsNullOrWhiteSpace(item.Placement.Key) ||
                !item.Placement.Key.StartsWith(snapshot.DrawingToken + ":",
                    StringComparison.OrdinalIgnoreCase) ||
                !existingByKey.TryAdd(item.Placement.Key, item.Placement))
            {
                return false;
            }
        }

        HashSet<string> detailKeys = new(StringComparer.OrdinalIgnoreCase);
        foreach (CadGeometryBlockContext2D item in snapshot.Blocks)
        {
            if (item?.Placement is null || !detailKeys.Add(item.Placement.Key) ||
                !existingByKey.TryGetValue(item.Placement.Key, out CadBlockPlacement2D? matching) ||
                !string.Equals(matching.BlockName, item.Placement.BlockName, StringComparison.OrdinalIgnoreCase) ||
                matching.Pose != item.Placement.Pose)
            {
                return false;
            }
        }

        HashSet<string> selectedKeys = new(StringComparer.OrdinalIgnoreCase);
        return snapshot.SelectedExistingKeys.All(item =>
            !string.IsNullOrWhiteSpace(item) && selectedKeys.Add(item) && existingByKey.ContainsKey(item));
    }

    private static bool ValidGap(double mm) => double.IsFinite(mm) && mm >= 0;

    private static CadDrawingDryRunResult2D Blocked(string token,
        IReadOnlyList<CadGeometryCaptureIssue2D> issues)
    {
        return new CadDrawingDryRunResult2D
        {
            Status = CadDrawingDryRunStatus.CaptureBlocked,
            DrawingToken = token,
            Issues = issues.ToArray()
        };
    }
}
