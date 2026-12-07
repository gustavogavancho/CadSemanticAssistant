using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Domain.Geometry;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Conversation state for constraint negotiation. This is a read-only application workflow,
/// not a CAD transaction and not an authenticated user-consent protocol.
/// </summary>
public enum ConstraintResolutionStage
{
    AwaitingSelection,
    AwaitingNegotiation,
    AwaitingClarification,
    InvalidInput,
    AwaitingConfirmation,
    Confirmed,
    Cancelled
}

/// <summary>One explainable, prevalidated option. Coordinates are WCS-XY millimetres.</summary>
public sealed class ExplainablePlacementOption2D
{
    public required string Id { get; init; }
    public required string Summary { get; init; }
    public required CadPoint2D TranslationMm { get; init; }
    public required double DisplacementMm { get; init; }
    public required IReadOnlyList<CadBlockPlacement2D> Proposed { get; init; }
    public required bool GeometryFeasible { get; init; }
}

/// <summary>Explicit user-requested change to a reviewed constraint context.</summary>
public sealed class ConstraintNegotiationRecord
{
    public required int FromRevision { get; init; }
    public required int ToRevision { get; init; }
    public required string UserInstruction { get; init; }
    public required GeometryAlternativeSearchStatus PreviousStatus { get; init; }
    public required GeometryAlternativeSearchStatus NewStatus { get; init; }
    public required bool ChangedGeometryContext { get; init; }
    public required bool ChangedSearchLimits { get; init; }
}

public sealed class InteractiveConstraintResolutionSession
{
    public required string SessionId { get; init; }
    public required int Revision { get; init; }
    public required ConstraintResolutionStage Stage { get; init; }
    public required GeometryAlternativeSearchStatus SearchStatus { get; init; }
    public required string IssueCode { get; init; }
    public required string Explanation { get; init; }
    public required string UserGuidance { get; init; }
    public required string ContextFingerprintSha256 { get; init; }
    public required string CatalogFingerprintSha256 { get; init; }
    public required RelativePlacementPlanRequest OriginalRequest { get; init; }
    public required GeometryAlternativeSearchOptions SearchOptions { get; init; }
    public required IReadOnlyList<ExplainablePlacementOption2D> Options { get; init; }
    public required IReadOnlyList<string> GeometryIssueCodes { get; init; }
    public IReadOnlyList<ConstraintNegotiationRecord> NegotiationHistory { get; init; } = [];
    public string? SelectedOptionId { get; init; }
    public string? LastUserInstruction { get; init; }
}

public enum ConstraintResolutionConfirmationStatus
{
    Confirmed,
    ExplicitConfirmationRequired,
    StaleContext,
    RevalidationFailed
}

/// <summary>
/// An application-level confirmation receipt containing candidate geometry.
/// CAD integration MUST re-read and revalidate the drawing inside its own write transaction.
/// This type does not apply or authorize an AutoCAD transaction.
/// </summary>
public sealed class ConstraintResolutionConfirmationResult
{
    public required ConstraintResolutionConfirmationStatus Status { get; init; }
    public required string IssueCode { get; init; }
    public required string Message { get; init; }
    public required InteractiveConstraintResolutionSession Session { get; init; }
    public IReadOnlyList<CadBlockPlacement2D> Proposed { get; init; } = [];
    public bool CanProceedToTransactionalRecheck => Status == ConstraintResolutionConfirmationStatus.Confirmed;
}

/// <summary>
/// v1.5/A3: deterministic, pure-application state transitions. No OpenAI calls, no DWG writes.
/// Every edit requires a caller-supplied revised request/options and a nonempty user instruction.
/// A selected alternative is never silently confirmed. Revision numbers prevent stale UI actions.
/// Fingerprints detect changes to the complete snapshot and catalog between review and confirmation.
/// They are consistency checks, NOT digital signatures or security authentication.
/// </summary>
public sealed class InteractiveConstraintResolutionService
{
    private static readonly JsonSerializerOptions FingerprintJsonOptions = new()
    {
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    private readonly IBlockCatalogProvider _catalogProvider;
    private readonly GeometryAlternativeGenerator2D _generator;
    private readonly GeometryCollisionValidator _collisionValidator;

    public InteractiveConstraintResolutionService(IBlockCatalogProvider catalogProvider)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _generator = new GeometryAlternativeGenerator2D(_catalogProvider);
        _collisionValidator = new GeometryCollisionValidator(_catalogProvider);
    }

    public InteractiveConstraintResolutionSession Start(string sessionId,
        RelativePlacementPlanRequest request, GeometryAlternativeSearchOptions? searchOptions = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            throw new ArgumentException("Session ID is required.", nameof(sessionId));
        }
        ArgumentNullException.ThrowIfNull(request);
        return BuildSession(sessionId.Trim(), 1, request,
            searchOptions ?? new GeometryAlternativeSearchOptions(), null);
    }

    public InteractiveConstraintResolutionSession Select(
        InteractiveConstraintResolutionSession session, int expectedRevision, string optionId)
    {
        EnsureEditable(session, expectedRevision, ConstraintResolutionStage.AwaitingSelection);
        if (string.IsNullOrWhiteSpace(optionId))
        {
            throw new ArgumentException("An option ID must be chosen by the user.", nameof(optionId));
        }
        ExplainablePlacementOption2D? choice = session.Options.SingleOrDefault(option =>
            string.Equals(option.Id, optionId.Trim(), StringComparison.Ordinal));
        if (choice is null || !choice.GeometryFeasible)
        {
            throw new ArgumentException("Unknown or infeasible placement option.", nameof(optionId));
        }
        return CopySession(session, session.Revision + 1,
            ConstraintResolutionStage.AwaitingConfirmation, choice.Id, session.LastUserInstruction);
    }

    /// <summary>
    /// A negotiation is an EXPLICIT user-provided modification, not a silent constraint relaxation.
    /// It invalidates any previously selected candidate and creates a new revision.
    /// Search limits can be changed without changing the geometry request.
    /// </summary>
    public InteractiveConstraintResolutionSession Revise(
        InteractiveConstraintResolutionSession session, int expectedRevision,
        RelativePlacementPlanRequest revisedRequest, string userInstruction,
        GeometryAlternativeSearchOptions? revisedOptions = null)
    {
        EnsureOpenAndCurrent(session, expectedRevision);
        ArgumentNullException.ThrowIfNull(revisedRequest);
        if (string.IsNullOrWhiteSpace(userInstruction))
        {
            throw new ArgumentException("An explicit user instruction is required.", nameof(userInstruction));
        }
        GeometryAlternativeSearchOptions options = revisedOptions ?? session.SearchOptions;
        if (Fingerprint(revisedRequest) == session.ContextFingerprintSha256 &&
            Fingerprint(options) == Fingerprint(session.SearchOptions))
        {
            throw new ArgumentException("Revision must change the request or search limits.",
                nameof(revisedRequest));
        }
        InteractiveConstraintResolutionSession rebuilt = BuildSession(session.SessionId,
            session.Revision + 1, revisedRequest, options, userInstruction.Trim());
        ConstraintNegotiationRecord record = new()
        {
            FromRevision = session.Revision,
            ToRevision = rebuilt.Revision,
            UserInstruction = userInstruction.Trim(),
            PreviousStatus = session.SearchStatus,
            NewStatus = rebuilt.SearchStatus,
            ChangedGeometryContext = session.ContextFingerprintSha256 != rebuilt.ContextFingerprintSha256,
            ChangedSearchLimits = Fingerprint(session.SearchOptions) != Fingerprint(rebuilt.SearchOptions)
        };
        ConstraintNegotiationRecord[] history = session.NegotiationHistory.Append(record).ToArray();
        return CopySession(rebuilt, rebuilt.Revision, rebuilt.Stage, null,
            rebuilt.LastUserInstruction, Array.AsReadOnly(history));
    }

    public InteractiveConstraintResolutionSession Cancel(
        InteractiveConstraintResolutionSession session, int expectedRevision)
    {
        EnsureOpenAndCurrent(session, expectedRevision);
        return CopySession(session, session.Revision + 1,
            ConstraintResolutionStage.Cancelled, null, session.LastUserInstruction);
    }

    /// <summary>
    /// The caller must pass a FRESH drawing snapshot collected at confirmation time,
    /// and must only pass explicitlyConfirmed=true after an actual user action.
    /// Even a successful result is not a DWG commit; the plugin must repeat an atomic
    /// snapshot check and geometry validation before writing to AutoCAD.
    /// </summary>
    public ConstraintResolutionConfirmationResult Confirm(
        InteractiveConstraintResolutionSession session, int expectedRevision,
        RelativePlacementPlanRequest latestDrawingSnapshot, bool explicitlyConfirmed)
    {
        EnsureEditable(session, expectedRevision, ConstraintResolutionStage.AwaitingConfirmation);
        ArgumentNullException.ThrowIfNull(latestDrawingSnapshot);

        if (!explicitlyConfirmed)
        {
            return Failed(session, ConstraintResolutionConfirmationStatus.ExplicitConfirmationRequired,
                "NEG-001", "The user has not explicitly confirmed the selected position.");
        }

        if (Fingerprint(latestDrawingSnapshot) != session.ContextFingerprintSha256 ||
            CatalogFingerprint() != session.CatalogFingerprintSha256)
        {
            return Failed(session, ConstraintResolutionConfirmationStatus.StaleContext,
                "NEG-002", "The drawing context or catalog has changed. Replan before confirming.");
        }

        GeometryAlternativeSearchResult recalculated = _generator.Generate(
            latestDrawingSnapshot, session.SearchOptions);
        IReadOnlyList<ExplainablePlacementOption2D> refreshed = PrepareOptions(recalculated,
            latestDrawingSnapshot);
        ExplainablePlacementOption2D? chosenNow = refreshed.SingleOrDefault(option =>
            string.Equals(option.Id, session.SelectedOptionId, StringComparison.Ordinal));
        ExplainablePlacementOption2D? chosenBefore = session.Options.SingleOrDefault(option =>
            string.Equals(option.Id, session.SelectedOptionId, StringComparison.Ordinal));
        if (chosenNow is null || chosenBefore is null || !chosenNow.GeometryFeasible ||
            !SamePlacements(chosenNow.Proposed, chosenBefore.Proposed))
        {
            return Failed(session, ConstraintResolutionConfirmationStatus.RevalidationFailed,
                "NEG-003", "The selected placement no longer matches the recomputed solution.");
        }

        GeometryCollisionValidationResult checkedGeometry = _collisionValidator.Validate(
            latestDrawingSnapshot.Existing.Select(item => item.Placement).ToArray(),
            chosenNow.Proposed,
            latestDrawingSnapshot.Specification.MinimumClearanceMm ?? 0);
        if (!checkedGeometry.IsValid)
        {
            return Failed(session, ConstraintResolutionConfirmationStatus.RevalidationFailed,
                "NEG-003", "The selected placement failed final geometric validation.");
        }

        InteractiveConstraintResolutionSession confirmed = CopySession(
            session, session.Revision + 1, ConstraintResolutionStage.Confirmed,
            session.SelectedOptionId, session.LastUserInstruction);
        return new ConstraintResolutionConfirmationResult
        {
            Status = ConstraintResolutionConfirmationStatus.Confirmed,
            IssueCode = "NEG-200",
            Message = "User confirmed the preview after snapshot and geometry revalidation; " +
                "AutoCAD must still revalidate atomically before any drawing mutation.",
            Session = confirmed,
            Proposed = ClonePlacements(chosenNow.Proposed)
        };
    }

    private InteractiveConstraintResolutionSession BuildSession(string id, int revision,
        RelativePlacementPlanRequest request, GeometryAlternativeSearchOptions limits,
        string? userInstruction)
    {
        RelativePlacementPlanRequest isolatedRequest = DeepClone(request);
        GeometryAlternativeSearchOptions isolatedLimits = CloneOptions(limits);
        GeometryAlternativeSearchResult search = _generator.Generate(isolatedRequest, isolatedLimits);
        IReadOnlyList<ExplainablePlacementOption2D> options = PrepareOptions(search, isolatedRequest);
        ConstraintResolutionStage stage = search.Status switch
        {
            GeometryAlternativeSearchStatus.AlternativesFound => ConstraintResolutionStage.AwaitingSelection,
            GeometryAlternativeSearchStatus.AlreadyFeasible => ConstraintResolutionStage.AwaitingSelection,
            GeometryAlternativeSearchStatus.NeedsClarification => ConstraintResolutionStage.AwaitingClarification,
            GeometryAlternativeSearchStatus.InvalidInput => ConstraintResolutionStage.InvalidInput,
            _ => ConstraintResolutionStage.AwaitingNegotiation
        };
        string[] conflictCodes = search.Baseline.GeometryValidation?.Issues
            .Select(issue => issue.RuleCode).Distinct(StringComparer.Ordinal).OrderBy(code => code)
            .ToArray() ?? [];

        return new InteractiveConstraintResolutionSession
        {
            SessionId = id,
            Revision = revision,
            Stage = stage,
            SearchStatus = search.Status,
            IssueCode = search.IssueCode,
            Explanation = search.Explanation,
            UserGuidance = Guidance(search.Status),
            ContextFingerprintSha256 = Fingerprint(isolatedRequest),
            CatalogFingerprintSha256 = CatalogFingerprint(),
            OriginalRequest = isolatedRequest,
            SearchOptions = isolatedLimits,
            Options = options,
            GeometryIssueCodes = Array.AsReadOnly(conflictCodes),
            LastUserInstruction = userInstruction,
            NegotiationHistory = Array.Empty<ConstraintNegotiationRecord>()
        };
    }

    private static IReadOnlyList<ExplainablePlacementOption2D> PrepareOptions(
        GeometryAlternativeSearchResult search, RelativePlacementPlanRequest request)
    {
        if (search.Status == GeometryAlternativeSearchStatus.AlreadyFeasible &&
            search.Baseline.IsGeometryFeasible)
        {
            ExplainablePlacementOption2D baselineOption = new()
            {
                Id = "BASE-001",
                Summary = "Mantener la ubicación original: ya cumple las restricciones geométricas.",
                TranslationMm = new CadPoint2D(0, 0),
                DisplacementMm = 0,
                Proposed = ClonePlacements(search.Baseline.Proposed),
                GeometryFeasible = true
            };
            return Array.AsReadOnly(new[] { baselineOption });
        }
        if (search.Status != GeometryAlternativeSearchStatus.AlternativesFound)
        {
            return Array.Empty<ExplainablePlacementOption2D>();
        }

        ExplainablePlacementOption2D[] result = search.Alternatives.Select(alternative =>
            new ExplainablePlacementOption2D
            {
                Id = alternative.Id,
                TranslationMm = alternative.TranslationMm,
                DisplacementMm = alternative.DisplacementMm,
                Proposed = ClonePlacements(alternative.Proposed),
                GeometryFeasible = alternative.IsGeometryFeasible,
                Summary = Describe(alternative, request)
            }).ToArray();
        return Array.AsReadOnly(result);
    }

    private static string Describe(GeometryPlacementAlternative2D alternative,
        RelativePlacementPlanRequest request)
    {
        string dx = alternative.TranslationMm.XMm.ToString("0.###", CultureInfo.InvariantCulture);
        string dy = alternative.TranslationMm.YMm.ToString("0.###", CultureInfo.InvariantCulture);
        string distance = alternative.DisplacementMm.ToString("0.###", CultureInfo.InvariantCulture);
        string minimum = (request.Specification.MinimumClearanceMm ?? 0)
            .ToString("0.###", CultureInfo.InvariantCulture);
        return $"Mover {alternative.Proposed.Count} bloque(s) ΔX={dx} mm, ΔY={dy} mm " +
            $"(desplazamiento={distance} mm). Lado solicitado: {request.Specification.Direction}; " +
            $"holgura mínima: {minimum} mm. Sin colisiones en el snapshot evaluado.";
    }

    private static string Guidance(GeometryAlternativeSearchStatus status)
    {
        return status switch
        {
            GeometryAlternativeSearchStatus.AlternativesFound =>
                "Elige una alternativa; después confirma expresamente antes de insertar.",
            GeometryAlternativeSearchStatus.AlreadyFeasible =>
                "La posición original es válida, pero debe seleccionarse y confirmarse.",
            GeometryAlternativeSearchStatus.NonRepairableGroupConflict =>
                "Los bloques se solapan entre sí: negocia separación, cantidad o distribución; " +
                "mover el conjunto completo no solucionará el problema.",
            GeometryAlternativeSearchStatus.FixedAbsoluteOrigin =>
                "El origen absoluto es obligatorio: pide al usuario un nuevo punto o autorización " +
                "explícita para modificar la ubicación.",
            GeometryAlternativeSearchStatus.NoFeasibleAlternative =>
                "No se halló alternativa dentro de la búsqueda acotada: consulta si se puede " +
                "ampliar radio/presupuesto o revisar la disposición. No implica imposibilidad global.",
            GeometryAlternativeSearchStatus.NeedsClarification =>
                "Aclara la referencia, dirección, selección o punto de inserción ambiguo.",
            _ => "Corrige los parámetros inválidos antes de continuar."
        };
    }

    private static InteractiveConstraintResolutionSession CopySession(
        InteractiveConstraintResolutionSession source, int revision, ConstraintResolutionStage stage,
        string? selectedOptionId, string? userInstruction,
        IReadOnlyList<ConstraintNegotiationRecord>? negotiationHistory = null)
    {
        return new InteractiveConstraintResolutionSession
        {
            SessionId = source.SessionId,
            Revision = revision,
            Stage = stage,
            SearchStatus = source.SearchStatus,
            IssueCode = source.IssueCode,
            Explanation = source.Explanation,
            UserGuidance = source.UserGuidance,
            ContextFingerprintSha256 = source.ContextFingerprintSha256,
            CatalogFingerprintSha256 = source.CatalogFingerprintSha256,
            OriginalRequest = source.OriginalRequest,
            SearchOptions = source.SearchOptions,
            Options = source.Options,
            GeometryIssueCodes = source.GeometryIssueCodes,
            NegotiationHistory = negotiationHistory ?? source.NegotiationHistory,
            SelectedOptionId = selectedOptionId,
            LastUserInstruction = userInstruction
        };
    }

    private static ConstraintResolutionConfirmationResult Failed(
        InteractiveConstraintResolutionSession session,
        ConstraintResolutionConfirmationStatus status, string code, string message)
    {
        return new ConstraintResolutionConfirmationResult
        {
            Session = session,
            Status = status,
            IssueCode = code,
            Message = message
        };
    }

    private static void EnsureEditable(InteractiveConstraintResolutionSession session,
        int expectedRevision, ConstraintResolutionStage stage)
    {
        EnsureOpenAndCurrent(session, expectedRevision);
        if (session.Stage != stage)
        {
            throw new InvalidOperationException($"Expected stage {stage}, actual {session.Stage}.");
        }
    }

    private static void EnsureOpenAndCurrent(InteractiveConstraintResolutionSession session,
        int expectedRevision)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session.Revision != expectedRevision)
        {
            throw new InvalidOperationException("Stale session revision; refresh the interaction.");
        }
        if (session.Stage is ConstraintResolutionStage.Confirmed or ConstraintResolutionStage.Cancelled)
        {
            throw new InvalidOperationException("The session is terminal.");
        }
    }

    private static bool SamePlacements(IReadOnlyList<CadBlockPlacement2D> left,
        IReadOnlyList<CadBlockPlacement2D> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }
        for (int index = 0; index < left.Count; index++)
        {
            CadBlockPlacement2D a = left[index];
            CadBlockPlacement2D b = right[index];
            if (a.Key != b.Key || a.BlockName != b.BlockName || a.Pose != b.Pose)
            {
                return false;
            }
        }
        return true;
    }

    private static IReadOnlyList<CadBlockPlacement2D> ClonePlacements(
        IReadOnlyList<CadBlockPlacement2D> placements)
    {
        CadBlockPlacement2D[] copy = placements.Select(placement => new CadBlockPlacement2D
        {
            Key = placement.Key,
            BlockName = placement.BlockName,
            Pose = placement.Pose
        }).ToArray();
        return Array.AsReadOnly(copy);
    }

    private static GeometryAlternativeSearchOptions CloneOptions(GeometryAlternativeSearchOptions options)
    {
        return new GeometryAlternativeSearchOptions
        {
            GridStepMm = options.GridStepMm,
            MaximumDisplacementMm = options.MaximumDisplacementMm,
            MaximumAlternatives = options.MaximumAlternatives,
            MaximumCandidatesToInspect = options.MaximumCandidatesToInspect
        };
    }

    private string CatalogFingerprint()
    {
        return Fingerprint(_catalogProvider.GetCatalog());
    }

    private static RelativePlacementPlanRequest DeepClone(RelativePlacementPlanRequest request)
    {
        string json = JsonSerializer.Serialize(request, FingerprintJsonOptions);
        return JsonSerializer.Deserialize<RelativePlacementPlanRequest>(json, FingerprintJsonOptions)
            ?? throw new InvalidOperationException("Could not clone planning context.");
    }

    private static string Fingerprint<T>(T value)
    {
        string json = JsonSerializer.Serialize(value, FingerprintJsonOptions);
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
