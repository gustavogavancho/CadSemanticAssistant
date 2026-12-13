using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Autodesk.AutoCAD.ApplicationServices;
using CadSemanticAssistant.Application.Geometry;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Application.Semantics.Configuration;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Geometry;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.Configuration.Catalog;
using CadSemanticAssistant.Infrastructure.Configuration.Semantics;
using CadSemanticAssistant.Plugin.Infrastructure;
using CadSemanticAssistant.Presentation.Wpf.Views;

namespace CadSemanticAssistant.Plugin.Services;

/// <summary>
/// One active visual review per AutoCAD instance, strictly bound to a Document object
/// and its original path. This cache is not an authorization to write the DWG.
/// Writer.Commit always recaptures/revalidates the full drawing in one transaction.
/// </summary>
public static class CadNlPaletteVisualWorkflow
{
    private static readonly object Sync = new();
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private static Pending? _pending;

    public static bool HasPending()
    {
        lock (Sync)
        {
            Expire();
            return _pending is not null;
        }
    }

    public static bool TryStage(Document document, string instruction, BlockInsertionRequest intent,
        CadDrawingGeometryContext2D snapshot, InteractiveConstraintResolutionSession session,
        string catalogPath, byte[] catalogSha256, out NlVisualReviewPresentation? presentation,
        out string error, int turnNumber = 1)
    {
        presentation = null;
        error = string.Empty;
        lock (Sync)
        {
            Expire();
            if (_pending is not null)
            {
                error = "Ya hay una revisión abierta. Cancélala antes de iniciar otra.";
                return false;
            }
            if (!CadConversationalInsertionExecutionPolicy.IsEligibleCopy(document.Name) ||
                session.Stage != ConstraintResolutionStage.AwaitingSelection ||
                session.Options.Count == 0)
            {
                error = "El dibujo o la sesión no son aptos para revisión visual.";
                return false;
            }
            JsonBlockCatalogProvider catalog = new(catalogPath);
            CatalogBlockDefinition? definition = catalog.GetCatalog().FindByBlockName(intent.BlockName);
            if (definition is null)
            {
                error = "Modelo de catálogo no encontrado.";
                return false;
            }
            IReadOnlyList<string> suggestions = new CadDrawingInsertionApprovalGate2D(catalog)
                .SuggestInstanceCodes(snapshot, definition.BlockName,
                    session.Options.Max(option => option.Proposed.Count));
            string identity = catalog.GetCatalog().InstanceIdentity.Attribute;
            List<NlVisualReviewOption> options = [];
            foreach (ExplainablePlacementOption2D option in session.Options)
            {
                List<NlVisualReviewBlock> blocks = [];
                for (int index = 0; index < option.Proposed.Count; index++)
                {
                    CadBlockPlacement2D placement = option.Proposed[index];
                    List<NlVisualReviewAttribute> attributes = [];
                    foreach (CatalogAttributeDefinition attribute in definition.Attributes)
                    {
                        bool isIdentity = string.Equals(attribute.Name, identity,
                            StringComparison.OrdinalIgnoreCase);
                        bool fixedValue = attribute.FixedValue is not null;
                        string? initialValue = isIdentity ? suggestions[index] : fixedValue
                            ? attribute.FixedValue : intent.Attributes.TryGetValue(attribute.Name,
                                out string? predicted) ? predicted : null;
                        attributes.Add(new NlVisualReviewAttribute
                        {
                            Name = attribute.Name,
                            Value = initialValue,
                            Editable = !fixedValue && !isIdentity,
                            Required = attribute.RequiredOnInsertion,
                            Unit = attribute.Unit,
                            DataType = attribute.Type,
                            Minimum = attribute.Minimum,
                            Maximum = attribute.Maximum,
                            Pattern = attribute.Pattern,
                            AllowedValues = attribute.AllowedValues ?? []
                        });
                    }
                    blocks.Add(new NlVisualReviewBlock
                    {
                        ProposalKey = placement.Key,
                        BlockName = placement.BlockName,
                        PositionText = Position(placement),
                        Attributes = attributes.AsReadOnly()
                    });
                }
                options.Add(new NlVisualReviewOption
                {
                    Id = option.Id,
                    Summary = option.Summary,
                    Positions = string.Join(" | ", option.Proposed.Select(Position)),
                    DisplacementMm = option.DisplacementMm,
                    Blocks = blocks.AsReadOnly()
                });
            }
            string uiSessionId = Guid.NewGuid().ToString("N");
            _pending = new Pending
            {
                Document = document,
                DocumentName = document.Name,
                StartedUtc = DateTimeOffset.UtcNow,
                SessionId = uiSessionId,
                TurnNumber = turnNumber,
                Original = session,
                Snapshot = snapshot,
                CatalogPath = catalogPath,
                CatalogSha256 = catalogSha256.ToArray(),
                Instruction = instruction,
                Intent = intent
            };
            presentation = new NlVisualReviewPresentation
            {
                SessionId = uiSessionId,
                TurnNumber = turnNumber,
                ConversationHistory = session.NegotiationHistory.Select(item =>
                    "Turno " + (item.ToRevision) + ": " + item.UserInstruction).ToArray(),
                DrawingName = document.Name,
                ModelName = definition.BlockName,
                Explanation = session.Explanation,
                Guidance = session.UserGuidance,
                ConflictCodes = string.Join(", ", session.GeometryIssueCodes),
                Options = options.AsReadOnly()
            };
            return true;
        }
    }

    /// <summary>Obtains a drawing-bound context for a fresh read-only capture.</summary>
    public static bool TryGetRevisionContext(Document document, string uiSessionId,
        out CadDrawingGeometryContext2D? snapshot, out string? catalogPath, out string error)
    {
        snapshot = null;
        catalogPath = null;
        lock (Sync)
        {
            if (!TryCurrent(document, uiSessionId, out Pending? pending, out error))
            {
                return false;
            }
            if (!IsCatalogCurrent(pending!))
            {
                error = "El catálogo ha cambiado. Cancela y planifica nuevamente.";
                return false;
            }
            snapshot = pending!.Snapshot;
            catalogPath = pending.CatalogPath;
            return true;
        }
    }

    /// <summary>
    /// A4: explicitly revise the SAME intent and reference using a bounded grammar.
    /// Rebuild with the existing negotiation service; rotate the UI token on success
    /// so old review/confirmation messages can never authorize a new proposal.
    /// </summary>
    public static bool TryRevise(Document document, CadNlVisualAction action,
        CadDrawingGeometryContext2D latestSnapshot,
        out NlVisualReviewPresentation? presentation, out string error)
    {
        presentation = null;
        lock (Sync)
        {
            if (!TryCurrent(document, action.SessionId, out Pending? pending, out error))
            {
                return false;
            }
            if (action.Kind != CadNlVisualActionKind.Revise ||
                !IsCatalogCurrent(pending!) ||
                !CadNlDrawingSnapshotGuard.IsUnchanged(pending!.Snapshot, latestSnapshot))
            {
                error = "El DWG o el catálogo han cambiado. Cancela y vuelve a planificar. Ninguna escritura.";
                return false;
            }
            if (!CadNlPlacementRevisionParser.TryApply(pending.Intent, action.RevisionText,
                out BlockInsertionRequest? updated, out error))
            {
                return false;
            }
            JsonBlockCatalogProvider catalog = new(pending.CatalogPath);
            string rulesPath = Path.Combine(PluginPaths.PluginDirectory,
                "Config", "reglas_dominio.v1.json");
            SemanticValidationSettings settings = JsonSemanticRuleSettingsLoader.Load(rulesPath);
            ConversationalGeometryBridgeResult2D bridge =
                new ConversationalInsertionGeometryBridge2D(catalog, settings)
                    .Adapt(updated!, pending.Snapshot);
            if (!bridge.CanPlan)
            {
                error = "No se pudo adaptar el refinamiento: " + string.Join(" | ", bridge.Issues.Take(6));
                return false;
            }
            CadDrawingDryRunResult2D dryRun = new CadDrawingDryRunPlanningService2D(catalog)
                .Prepare(Guid.NewGuid().ToString("N"), pending.Snapshot, bridge.Input!);
            if (dryRun.Status != CadDrawingDryRunStatus.Prepared || dryRun.Request is null)
            {
                error = "El refinamiento no produjo un plan válido.";
                return false;
            }
            InteractiveConstraintResolutionSession revised;
            try
            {
                revised = new InteractiveConstraintResolutionService(catalog).Revise(
                    pending.Original, pending.Original.Revision, dryRun.Request,
                    action.RevisionText!, pending.Original.SearchOptions);
            }
            catch (ArgumentException exception)
            {
                error = "Refinamiento rechazado: " + exception.Message;
                return false;
            }
            if (revised.Stage != ConstraintResolutionStage.AwaitingSelection ||
                revised.Options.Count == 0)
            {
                error = "No se encontraron posiciones viables. Mantén la propuesta anterior o prueba otro cambio.";
                return false;
            }
            // No mutation until the complete new session is proven viable.
            _pending = null;
            try
            {
                if (!TryStage(document, pending.Instruction + " | " + action.RevisionText,
                    updated!, pending.Snapshot, revised, pending.CatalogPath,
                    pending.CatalogSha256, out presentation, out error, pending.TurnNumber + 1))
                {
                    _pending = pending; // The old proposal is still reviewable.
                    return false;
                }
                return true;
            }
            catch
            {
                _pending = pending;
                throw;
            }
        }
    }

    public static bool TryReview(Document document, CadNlVisualAction request,
        out NlVisualConfirmationPresentation? confirmation, out string error)
    {
        confirmation = null;
        lock (Sync)
        {
            if (!TryCurrent(document, request.SessionId, out Pending? pending, out error))
            {
                return false;
            }
            if (pending!.Selected is not null)
            {
                error = "Ya se revisó una alternativa. Cancela y planifica nuevamente para modificarla.";
                return false;
            }
            if (!IsCatalogCurrent(pending))
            {
                _pending = null;
                error = "El catálogo ha cambiado. Planifica nuevamente.";
                return false;
            }
            JsonBlockCatalogProvider catalog = new(pending.CatalogPath);
            InteractiveConstraintResolutionSession selected;
            try
            {
                selected = new InteractiveConstraintResolutionService(catalog).Select(
                    pending.Original, pending.Original.Revision, request.OptionId ?? string.Empty);
            }
            catch (ArgumentException)
            {
                error = "Alternativa inexistente o no factible.";
                return false;
            }
            ExplainablePlacementOption2D choice = selected.Options.Single(option =>
                option.Id == selected.SelectedOptionId);
            if (request.AttributesByProposalKey.Count != choice.Proposed.Count)
            {
                error = "El número de formularios no coincide con los bloques propuestos.";
                return false;
            }
            CatalogBlockDefinition? definition = catalog.GetCatalog().FindByBlockName(pending.Intent.BlockName);
            if (definition is null)
            {
                error = "Definición no disponible.";
                return false;
            }
            string identity = catalog.GetCatalog().InstanceIdentity.Attribute;
            IReadOnlyList<string> suggestions = new CadDrawingInsertionApprovalGate2D(catalog)
                .SuggestInstanceCodes(pending.Snapshot, definition.BlockName, choice.Proposed.Count);
            Dictionary<string, IReadOnlyDictionary<string, string?>> byKey =
                new(StringComparer.OrdinalIgnoreCase);
            List<string> reviewLines = ["DWG: " + document.Name, "Alternativa: " + choice.Id];
            for (int index = 0; index < choice.Proposed.Count; index++)
            {
                CadBlockPlacement2D placement = choice.Proposed[index];
                if (!request.AttributesByProposalKey.TryGetValue(placement.Key,
                    out IReadOnlyDictionary<string, string?>? edited) || edited is null)
                {
                    error = "Faltan datos del bloque propuesto " + (index + 1);
                    return false;
                }
                HashSet<string> editableNames = definition.Attributes.Where(attribute =>
                    attribute.FixedValue is null &&
                    !string.Equals(attribute.Name, identity, StringComparison.OrdinalIgnoreCase))
                    .Select(attribute => attribute.Name)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (edited.Keys.Any(key => !editableNames.Contains(key)))
                {
                    error = "La paleta intentó cambiar un atributo fijo o desconocido.";
                    return false;
                }
                Dictionary<string, string?> values = new(StringComparer.OrdinalIgnoreCase);
                foreach (CatalogAttributeDefinition attribute in definition.Attributes)
                {
                    string? value = string.Equals(attribute.Name, identity, StringComparison.OrdinalIgnoreCase)
                        ? suggestions[index] : attribute.FixedValue is not null ? attribute.FixedValue
                        : edited.TryGetValue(attribute.Name, out string? supplied) ? supplied?.Trim() : null;
                    if (attribute.RequiredOnInsertion && string.IsNullOrWhiteSpace(value))
                    {
                        error = $"Falta {attribute.Name} en el bloque #{index + 1}.";
                        return false;
                    }
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        values.Add(attribute.Name, value);
                    }
                }
                byKey.Add(placement.Key, values);
                reviewLines.Add($"#{index + 1} {Position(placement)} | " +
                    string.Join(", ", values.Select(item => item.Key + "=" + item.Value)));
            }
            // Apply the same domain-specific semantic settings used by the legacy
            // CSA_INSERT_NL review, before showing the final confirmation button.
            string rulesPath = Path.Combine(PluginPaths.PluginDirectory,
                "Config", "reglas_dominio.v1.json");
            SemanticValidationSettings settings = JsonSemanticRuleSettingsLoader.Load(rulesPath);
            BlockInsertionBatch batch = new()
            {
                Proposed = choice.Proposed.Select(placement => new BlockInsertionDraft
                {
                    BlockName = placement.BlockName,
                    Attributes = byKey[placement.Key]
                }).ToArray(),
                Existing = pending.Snapshot.Blocks.Select(existing => new ExistingBlockSnapshot
                {
                    BlockName = existing.Placement.BlockName,
                    Attributes = existing.Attributes
                }).ToArray()
            };
            SemanticValidationResult semantic = new BlockInsertionSemanticValidator(catalog, settings)
                .Validate(batch);
            if (!semantic.IsValid)
            {
                error = "Validación semántica: " + string.Join(" | ", semantic.Issues.Take(6)
                    .Select(issue => $"{issue.RuleCode}: {issue.Message}"));
                return false;
            }
            // Same-snapshot validation is a PREVIEW only, never proof the current DWG
            // is unchanged. The writer will perform a fresh transactional recapture.
            CadInsertionGateResult2D gate = new CadDrawingInsertionApprovalGate2D(catalog)
                .Authorize(pending.Snapshot, pending.Snapshot, selected, byKey, true);
            if (!gate.CanCommit)
            {
                error = $"[{gate.Code}] {gate.Explanation}";
                return false;
            }
            pending.Selected = selected;
            pending.AttributesByKey = byKey;
            confirmation = new NlVisualConfirmationPresentation
            {
                SessionId = pending.SessionId,
                DrawingName = pending.DocumentName,
                Summary = string.Join(Environment.NewLine, reviewLines)
            };
            error = string.Empty;
            return true;
        }
    }

    /// <summary>One-shot transfer of a fully reviewed workflow to a single CAD command.</summary>
    public static bool TryConsumeForCommit(Document document, string sessionId,
        out CadNlVisualCommit? commit, out string error)
    {
        commit = null;
        lock (Sync)
        {
            if (!TryCurrent(document, sessionId, out Pending? pending, out error))
            {
                return false;
            }
            if (pending!.Selected is null || pending.AttributesByKey is null)
            {
                error = "Todavía no existe una revisión válida. Ninguna escritura.";
                return false;
            }
            _pending = null; // No repeat confirmation or duplicate insertion.
            commit = new CadNlVisualCommit
            {
                Snapshot = pending.Snapshot,
                SelectedSession = pending.Selected,
                AttributesByKey = pending.AttributesByKey,
                CatalogPath = pending.CatalogPath,
                CatalogSha256 = pending.CatalogSha256
            };
            error = string.Empty;
            return true;
        }
    }

    public static bool Cancel(Document document, string sessionId)
    {
        lock (Sync)
        {
            if (!TryCurrent(document, sessionId, out _, out _))
            {
                return false;
            }
            _pending = null;
            return true;
        }
    }

    private static bool TryCurrent(Document document, string sessionId,
        out Pending? pending, out string error)
    {
        Expire();
        pending = _pending;
        if (pending is null || !ReferenceEquals(document, pending.Document) ||
            !string.Equals(document.Name, pending.DocumentName, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(sessionId, pending.SessionId, StringComparison.Ordinal) ||
            !CadConversationalInsertionExecutionPolicy.IsEligibleCopy(document.Name))
        {
            error = "Sesión caducada, DWG distinto o token de revisión incorrecto. Replanifica.";
            return false;
        }
        error = string.Empty;
        return true;
    }

    private static void Expire()
    {
        if (_pending is not null &&
            (DateTimeOffset.UtcNow < _pending.StartedUtc ||
             DateTimeOffset.UtcNow - _pending.StartedUtc >= Lifetime))
        {
            _pending = null;
        }
    }

    private static bool IsCatalogCurrent(Pending pending)
    {
        return File.Exists(pending.CatalogPath) &&
            SHA256.HashData(File.ReadAllBytes(pending.CatalogPath)).SequenceEqual(pending.CatalogSha256);
    }

    private static string Position(CadBlockPlacement2D placement)
    {
        return placement.BlockName + " (" +
            placement.Pose.OriginMm.XMm.ToString("0.###", CultureInfo.InvariantCulture) + ", " +
            placement.Pose.OriginMm.YMm.ToString("0.###", CultureInfo.InvariantCulture) + ") mm";
    }

    private sealed class Pending
    {
        public required Document Document { get; init; }
        public required string DocumentName { get; init; }
        public required DateTimeOffset StartedUtc { get; init; }
        public required string SessionId { get; init; }
        public required int TurnNumber { get; init; }
        public required string Instruction { get; init; }
        public required BlockInsertionRequest Intent { get; init; }
        public required CadDrawingGeometryContext2D Snapshot { get; init; }
        public required InteractiveConstraintResolutionSession Original { get; init; }
        public required string CatalogPath { get; init; }
        public required byte[] CatalogSha256 { get; init; }
        public InteractiveConstraintResolutionSession? Selected { get; set; }
        public IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>>? AttributesByKey { get; set; }
    }
}

public sealed class CadNlVisualCommit
{
    public required CadDrawingGeometryContext2D Snapshot { get; init; }
    public required InteractiveConstraintResolutionSession SelectedSession { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<string, string?>> AttributesByKey { get; init; }
    public required string CatalogPath { get; init; }
    public required byte[] CatalogSha256 { get; init; }
}
