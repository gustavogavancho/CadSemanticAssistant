using CadSemanticAssistant.Application.Catalog;
using CadSemanticAssistant.Application.Insertions.Validation;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// The read-only, deterministic contract between NL interpretation and DWG planning.
/// No incomplete or unsupported spatial instruction is silently converted into a
/// geometry operation. This component never talks to OpenAI or AutoCAD.
/// </summary>
public sealed class ConversationalInsertionGeometryBridge2D
{
    private const double DefaultGapMm = 500;
    private readonly IBlockCatalogProvider _catalogProvider;
    private readonly SemanticValidationSettings _settings;

    public ConversationalInsertionGeometryBridge2D(
        IBlockCatalogProvider catalogProvider, SemanticValidationSettings? settings = null)
    {
        _catalogProvider = catalogProvider ?? throw new ArgumentNullException(nameof(catalogProvider));
        _settings = settings ?? new SemanticValidationSettings();
    }

    public ConversationalGeometryBridgeResult2D Adapt(
        BlockInsertionRequest interpreted, CadDrawingGeometryContext2D snapshot)
    {
        ArgumentNullException.ThrowIfNull(interpreted);
        ArgumentNullException.ThrowIfNull(snapshot);
        List<string> issues = [];

        if (!snapshot.IsSafeForGeometryPlanning)
        {
            issues.Add("NL-101: el dibujo contiene geometría no modelada o unidades incompatibles.");
        }
        if (interpreted.Kind != CadInstructionKind.Insert)
        {
            issues.Add("NL-102: la instrucción no es una inserción; ninguna operación se ejecutará.");
        }

        CatalogBlockDefinition? definition = _catalogProvider.GetCatalog().FindByBlockName(
            interpreted.BlockName);
        if (definition is null || !definition.InsertionEnabled)
        {
            issues.Add("NL-103: el modelo solicitado no está habilitado en el catálogo.");
        }
        if (interpreted.Quantity < _settings.MinimumInsertions ||
            interpreted.Quantity > _settings.MaximumInsertions || interpreted.Quantity > 20)
        {
            issues.Add($"NL-104: cantidad fuera de [{_settings.MinimumInsertions}, " +
                $"{Math.Min(_settings.MaximumInsertions, 20)}].");
        }

        PlacementSpecification placement = interpreted.Placement ?? new PlacementSpecification();
        if (placement.Direction is not (RelativeDirection.Right or RelativeDirection.Left or
            RelativeDirection.Above or RelativeDirection.Below))
        {
            issues.Add("NL-105: indica una dirección inequívoca: derecha, izquierda, arriba o abajo.");
        }

        if (placement.Reference == PlacementReference.SelectedEntity)
        {
            if (snapshot.SelectedExistingKeys.Count != 1)
            {
                issues.Add("NL-106: selecciona exactamente un bloque CAD antes del comando.");
            }
        }
        else if (placement.Reference == PlacementReference.InstanceCode)
        {
            string? code = placement.ReferenceInstanceCode?.Trim();
            int matches = string.IsNullOrWhiteSpace(code) ? 0 : snapshot.Blocks.Count(item =>
                string.Equals(item.InstanceCode, code, StringComparison.OrdinalIgnoreCase));
            if (matches != 1)
            {
                issues.Add("NL-107: INSTANCE_CODE debe identificar un único bloque del DWG.");
            }
        }
        else
        {
            issues.Add("NL-108: referencia sin resolver. Especifica 'bloque seleccionado' " +
                "o un INSTANCE_CODE único y vuelve a formular la instrucción.");
        }

        foreach (string requirement in placement.UnsupportedRequirements ?? [])
        {
            if (!string.IsNullOrWhiteSpace(requirement))
            {
                issues.Add($"NL-109: requisito todavía no ejecutable: {requirement}");
            }
        }

        if (placement.InterBlockSpacingMm is double spacing &&
            (!double.IsFinite(spacing) || spacing < 0))
        {
            issues.Add("NL-110: la separación debe ser finita y no negativa.");
        }
        if (placement.MinimumClearanceMm is double clearance &&
            (!double.IsFinite(clearance) || clearance < 0))
        {
            issues.Add("NL-111: la holgura debe ser finita y no negativa.");
        }

        if (definition is not null)
        {
            HashSet<string> allowed = definition.Attributes.Select(attribute => attribute.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            string identity = _catalogProvider.GetCatalog().InstanceIdentity.Attribute;
            foreach (KeyValuePair<string, string?> attribute in interpreted.Attributes ??
                new Dictionary<string, string?>())
            {
                if (!allowed.Contains(attribute.Key))
                {
                    issues.Add($"NL-112: atributo desconocido '{attribute.Key}'.");
                }
                if (string.Equals(attribute.Key, identity, StringComparison.OrdinalIgnoreCase))
                {
                    issues.Add("NL-113: INSTANCE_CODE se genera de forma determinista; " +
                        "no se admite un código generado por el LLM.");
                }
                CatalogAttributeDefinition? catalogAttribute = definition.Attributes.FirstOrDefault(item =>
                    string.Equals(item.Name, attribute.Key, StringComparison.OrdinalIgnoreCase));
                if (catalogAttribute?.FixedValue is string fixedValue &&
                    !string.Equals(fixedValue, attribute.Value, StringComparison.Ordinal))
                {
                    issues.Add($"NL-114: {attribute.Key} es fijo en el catálogo ({fixedValue}).");
                }
            }
        }

        if (issues.Count > 0)
        {
            return new ConversationalGeometryBridgeResult2D { Issues = issues.AsReadOnly() };
        }

        // The v1.3 intent schema has a single spacing value. For one block it
        // describes the reference gap; for multiple blocks it describes the
        // inter-block gap. Show both effective defaults during the final review.
        double referenceGap = interpreted.Quantity == 1
            ? placement.InterBlockSpacingMm ?? DefaultGapMm : DefaultGapMm;
        double interBlockGap = interpreted.Quantity > 1
            ? placement.InterBlockSpacingMm ?? DefaultGapMm : DefaultGapMm;

        return new ConversationalGeometryBridgeResult2D
        {
            Input = new CadDrawingDryRunPlacementInput2D
            {
                BlockName = definition!.BlockName,
                Quantity = interpreted.Quantity,
                Reference = placement.Reference,
                Direction = placement.Direction,
                ReferenceInstanceCode = placement.Reference == PlacementReference.InstanceCode
                    ? placement.ReferenceInstanceCode?.Trim() : null,
                ReferenceGapMm = referenceGap,
                InterBlockGapMm = interBlockGap,
                MinimumClearanceMm = placement.MinimumClearanceMm ?? 0
            }
        };
    }
}

public sealed class ConversationalGeometryBridgeResult2D
{
    public CadDrawingDryRunPlacementInput2D? Input { get; init; }
    public IReadOnlyList<string> Issues { get; init; } = [];
    public bool CanPlan => Input is not null && Issues.Count == 0;
}
