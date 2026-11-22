using System.Globalization;
using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Insertions.Interpretetions;

/// <summary>
/// Converts an interpreted intent into explicit drafts, without touching AutoCAD.
/// Fixed MODEL/TYPE and unique provisional codes come from deterministic application
/// logic, NEVER from an LLM. Codes are not reserved; recheck against the live drawing
/// before a future transaction (v1.7).
/// </summary>
public sealed class BlockInsertionPreparationService
{
    private readonly IBlockCatalogProvider _catalogProvider;
    private readonly BlockInsertionSemanticValidator _validator;
    private readonly SemanticValidationSettings _settings;

    public BlockInsertionPreparationService(
        IBlockCatalogProvider catalogProvider,
        BlockInsertionSemanticValidator validator,
        SemanticValidationSettings? settings = null)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _settings = settings ?? new SemanticValidationSettings();
    }

    public InsertionPreparationResult Prepare(
        BlockInsertionRequest request,
        IReadOnlyList<ExistingBlockSnapshot> existing,
        int selectedEntityCount = 0)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(existing);
        if (request.Kind != CadInstructionKind.Insert)
        {
            return new InsertionPreparationResult { Kind = request.Kind };
        }

        List<string> questions = [];
        if (request.Quantity < _settings.MinimumInsertions ||
            request.Quantity > _settings.MaximumInsertions)
        {
            return new InsertionPreparationResult
            {
                Kind = request.Kind,
                Placement = request.Placement ?? new PlacementSpecification(),
                SemanticValidation = new SemanticValidationResult([
                    new SemanticValidationIssue("SEM-005",
                        $"Requested quantity {request.Quantity} is outside " +
                        $"[{_settings.MinimumInsertions}, {_settings.MaximumInsertions}].")])
            };
        }

        BlockCatalog catalog = _catalogProvider.GetCatalog();
        CatalogBlockDefinition? definition = catalog.FindByBlockName(request.BlockName);
        PlacementSpecification placement = request.Placement ?? new PlacementSpecification();
        ValidatePlacement(placement, existing, selectedEntityCount, questions);

        Dictionary<string, string?> attributes =
            new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, string?> entry in
                 request.Attributes ?? new Dictionary<string, string?>())
        {
            // Do not silently erase case-variant duplicate attributes.
            if (string.IsNullOrWhiteSpace(entry.Key) ||
                !attributes.TryAdd(entry.Key, entry.Value))
            {
                questions.Add($"El atributo '{entry.Key}' aparece duplicado o vacío.");
            }
        }

        if (definition is not null)
        {
            // Only catalog fixed values are supplied automatically.
            foreach (CatalogAttributeDefinition attribute in definition.Attributes)
            {
                if (attribute.FixedValue is not null &&
                    !attributes.ContainsKey(attribute.Name))
                {
                    attributes.Add(attribute.Name, attribute.FixedValue);
                }
            }
        }

        string identity = catalog.InstanceIdentity.Attribute;
        bool explicitCode = attributes.TryGetValue(identity, out string? providedCode) &&
            !string.IsNullOrWhiteSpace(providedCode);
        if (request.Quantity > 1 && explicitCode)
        {
            questions.Add("Has indicado un único INSTANCE_CODE para varios bloques; " +
                "quita el código para asignar identificadores provisionales únicos.");
        }

        HashSet<string> occupied = new(StringComparer.OrdinalIgnoreCase);
        foreach (ExistingBlockSnapshot item in existing)
        {
            if (TryGet(item.Attributes, identity, out string? code) &&
                !string.IsNullOrWhiteSpace(code))
            {
                occupied.Add(code.Trim());
            }
        }

        List<BlockInsertionDraft> proposed = [];
        string prefix = definition?.SemanticType switch
        {
            "Rack" => "RA",
            "Machine" => "MA",
            "Complement" when string.Equals(definition.BlockName, "BEACON_A", StringComparison.OrdinalIgnoreCase) => "BE",
            "Complement" => "BU",
            _ => "XX"
        };

        for (int i = 0; i < request.Quantity; i++)
        {
            Dictionary<string, string?> values = new(attributes, StringComparer.OrdinalIgnoreCase);
            if (!explicitCode)
            {
                string? nextCode = NextAvailableCode(prefix, occupied);
                if (nextCode is null)
                {
                    questions.Add("No quedan códigos de instancia provisionales disponibles.");
                }
                else
                {
                    values[identity] = nextCode;
                    occupied.Add(nextCode);
                }
            }
            proposed.Add(new BlockInsertionDraft
            {
                BlockName = request.BlockName,
                Attributes = values
            });
        }

        BlockInsertionBatch batch = new() { Proposed = proposed, Existing = existing };
        SemanticValidationResult validation = _validator.Validate(batch);
        foreach (SemanticValidationIssue issue in validation.Issues)
        {
            if (issue.RuleCode == "SEM-002" && issue.AttributeName is not null)
            {
                questions.Add($"Falta especificar el atributo obligatorio '{issue.AttributeName}'.");
            }
        }

        return new InsertionPreparationResult
        {
            Kind = request.Kind,
            Batch = batch,
            Placement = placement,
            SemanticValidation = validation,
            Clarifications = questions.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        };
    }

    private static string? NextAvailableCode(string prefix, HashSet<string> used)
    {
        for (int i = 1; i <= 999; i++)
        {
            string value = prefix + "-" + i.ToString("000", CultureInfo.InvariantCulture);
            if (!used.Contains(value))
            {
                return value;
            }
        }
        return null;
    }

    private static void ValidatePlacement(
        PlacementSpecification placement, IReadOnlyList<ExistingBlockSnapshot> existing,
        int selectionCount, List<string> questions)
    {
        if (placement.Reference == PlacementReference.SelectedEntity && selectionCount != 1)
        {
            questions.Add("Selecciona exactamente una entidad de referencia en AutoCAD.");
        }
        if (placement.Reference == PlacementReference.Unresolved ||
            placement.Direction == RelativeDirection.Unresolved)
        {
            questions.Add("La referencia u orientación espacial es ambigua.");
        }
        if (placement.Direction != RelativeDirection.None &&
            placement.Reference == PlacementReference.None)
        {
            questions.Add("Se indicó una dirección pero falta una entidad de referencia.");
        }
        if (placement.Reference == PlacementReference.InstanceCode)
        {
            string? requested = placement.ReferenceInstanceCode?.Trim();
            int matches = string.IsNullOrWhiteSpace(requested) ? 0 : existing.Count(x =>
                TryGet(x.Attributes, "INSTANCE_CODE", out string? code) &&
                string.Equals(code?.Trim(), requested, StringComparison.OrdinalIgnoreCase));
            if (matches != 1)
            {
                questions.Add("El código de la entidad de referencia debe identificar " +
                    "exactamente un bloque existente.");
            }
        }
        if (placement.InterBlockSpacingMm is double spacing &&
            (double.IsNaN(spacing) || double.IsInfinity(spacing) || spacing < 0))
        {
            questions.Add("La separación entre bloques debe ser positiva o cero.");
        }
        if (placement.MinimumClearanceMm is double clearance &&
            (double.IsNaN(clearance) || double.IsInfinity(clearance) || clearance < 0))
        {
            questions.Add("La distancia libre mínima debe ser positiva o cero.");
        }
        foreach (string constraint in placement.UnsupportedRequirements ?? [])
        {
            if (!string.IsNullOrWhiteSpace(constraint))
            {
                questions.Add($"Restricción espacial aún no interpretada: {constraint}");
            }
        }
    }

    private static bool TryGet(
        IReadOnlyDictionary<string, string?> values, string key, out string? value)
    {
        if (values.TryGetValue(key, out value))
        {
            return true;
        }
        foreach (KeyValuePair<string, string?> pair in values)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }
        value = null;
        return false;
    }
}
