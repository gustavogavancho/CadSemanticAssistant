using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;

/// <summary>
/// Catalog-scoped, deterministic canonicalization of enumerated attribute values.
/// The LLM may preserve user language ("rojo", "fija") even though the catalog
/// specifies canonical values ("Red", "Steady"). The transformation is explicit,
/// auditable, and only applies to an attribute whose catalog definition permits
/// the target canonical value. Unknown values remain unchanged for validation.
/// </summary>
public static class CatalogAttributeValueCanonicalizer
{
    private static readonly IReadOnlyDictionary<string, string> ColorAliases =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["AMBAR"] = "Amber",
            ["AMBER"] = "Amber",
            ["VERDE"] = "Green",
            ["GREEN"] = "Green",
            ["ROJO"] = "Red",
            ["ROJA"] = "Red",
            ["RED"] = "Red"
        };

    private static readonly IReadOnlyDictionary<string, string> ModeAliases =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["FIJA"] = "Steady",
            ["FIJO"] = "Steady",
            ["CONSTANTE"] = "Steady",
            ["CONTINUA"] = "Steady",
            ["CONTINUO"] = "Steady",
            ["STEADY"] = "Steady",
            ["EMISION CONSTANTE"] = "Steady",
            ["SENAL CONTINUA"] = "Steady",
            ["LUZ FIJA"] = "Steady",
            ["LUZ CONTINUA"] = "Steady",
            ["INTERMITENTE"] = "Flash",
            ["PARPADEANTE"] = "Flash",
            ["FLASH"] = "Flash",
            ["DESTELLO PARPADEANTE"] = "Flash",
            ["LUZ INTERMITENTE"] = "Flash",
            ["PARPADEA"] = "Flash",
            ["PARPADEANDO"] = "Flash",
            ["PARPADEO"] = "Flash"
        };

    public static CatalogCanonicalizationResult Normalize(
        BlockInsertionRequest request,
        BlockCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(catalog);

        if (request.Kind != CadInstructionKind.Insert)
        {
            return new CatalogCanonicalizationResult(request, Array.Empty<CatalogCanonicalizationChange>());
        }

        CatalogBlockDefinition? block = catalog.FindByBlockName(request.BlockName);
        if (block is null)
        {
            return new CatalogCanonicalizationResult(request, Array.Empty<CatalogCanonicalizationChange>());
        }

        Dictionary<string, string?> attributes = new(StringComparer.OrdinalIgnoreCase);
        List<CatalogCanonicalizationChange> changes = new();

        foreach (KeyValuePair<string, string?> attribute in request.Attributes)
        {
            string? original = attribute.Value;
            string? normalized = original;
            CatalogAttributeDefinition? definition = block.Attributes.FirstOrDefault(
                candidate => string.Equals(candidate.Name, attribute.Key, StringComparison.OrdinalIgnoreCase));

            if (original is not null && definition?.AllowedValues is { Length: > 0 })
            {
                normalized = CanonicalizeAllowedValue(definition, original);
            }

            attributes.Add(attribute.Key, normalized);
            if (!string.Equals(original, normalized, StringComparison.Ordinal))
            {
                changes.Add(new CatalogCanonicalizationChange(
                    attribute.Key, original ?? string.Empty, normalized ?? string.Empty));
            }
        }

        // A user instruction to leave an optional attribute unspecified is NOT
        // a spatial constraint. Filter only a narrowly recognized, source-backed
        // omission marker; never remove a genuine unsupported requirement.
        List<string> retainedUnsupported = new();
        List<string> removedNonConstraints = new();
        foreach (string requirement in request.Placement.UnsupportedRequirements)
        {
            if (IsExplicitColorOmissionMarker(request, block, requirement))
            {
                removedNonConstraints.Add(requirement);
            }
            else
            {
                retainedUnsupported.Add(requirement);
            }
        }

        if (changes.Count == 0 && removedNonConstraints.Count == 0)
        {
            return new CatalogCanonicalizationResult(request, Array.Empty<CatalogCanonicalizationChange>());
        }

        PlacementSpecification replacementPlacement = request.Placement;
        if (removedNonConstraints.Count > 0)
        {
            replacementPlacement = new PlacementSpecification
            {
                Reference = request.Placement.Reference,
                Direction = request.Placement.Direction,
                ReferenceInstanceCode = request.Placement.ReferenceInstanceCode,
                InterBlockSpacingMm = request.Placement.InterBlockSpacingMm,
                MinimumClearanceMm = request.Placement.MinimumClearanceMm,
                UnsupportedRequirements = retainedUnsupported.AsReadOnly()
            };
        }

        BlockInsertionRequest replacement = new()
        {
            OriginalText = request.OriginalText,
            Kind = request.Kind,
            BlockName = request.BlockName,
            Quantity = request.Quantity,
            Attributes = attributes,
            Placement = replacementPlacement
        };

        return new CatalogCanonicalizationResult(replacement, changes.AsReadOnly())
        {
            RemovedNonConstraints = removedNonConstraints.AsReadOnly()
        };
    }

    private static bool IsExplicitColorOmissionMarker(
        BlockInsertionRequest request,
        CatalogBlockDefinition block,
        string requirement)
    {
        // Never reinterpret arbitrary requirements as omissions. The rule is
        // restricted to a BEACON_A color, which must actually be unspecified.
        if (!string.Equals(block.BlockName, "BEACON_A", StringComparison.OrdinalIgnoreCase) ||
            request.Attributes.Keys.Any(key => string.Equals(key, "COLOR", StringComparison.OrdinalIgnoreCase)) ||
            !block.Attributes.Any(attribute => string.Equals(attribute.Name, "COLOR", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (!string.Equals(FoldAccentAndCase(requirement), "DEJA PENDIENTE EL COLOR", StringComparison.Ordinal))
        {
            return false;
        }

        // The text must contain an explicit, affirmative clause (not merely
        // an LLM-generated unsupportedRequirements entry). By matching only
        // clause starts, "no deja pendiente el color" cannot be erased.
        string original = FoldAccentAndCase(request.OriginalText);
        return Regex.IsMatch(
            original,
            @"(?:^|[,;:]\s*|\bPERO\s+|\bY\s+)DEJA PENDIENTE EL COLOR(?=\s*(?:[.!?;]|$|,))",
            RegexOptions.CultureInvariant);
    }

    private static string CanonicalizeAllowedValue(CatalogAttributeDefinition definition, string value)
    {
        string trimmed = value.Trim();
        string[] allowedValues = definition.AllowedValues ?? Array.Empty<string>();

        // Canonical values already supplied in English, with different casing,
        // are always safe to resolve against the exact catalog entry.
        foreach (string allowed in allowedValues)
        {
            if (string.Equals(trimmed, allowed, StringComparison.OrdinalIgnoreCase))
            {
                return allowed;
            }
        }

        IReadOnlyDictionary<string, string>? aliases = definition.Name.ToUpperInvariant() switch
        {
            "COLOR" => ColorAliases,
            "MODE" => ModeAliases,
            _ => null
        };

        string key = FoldAccentAndCase(trimmed);
        if (aliases is not null && aliases.TryGetValue(key, out string? target))
        {
            foreach (string allowed in allowedValues)
            {
                if (string.Equals(allowed, target, StringComparison.OrdinalIgnoreCase))
                {
                    return allowed;
                }
            }
        }

        // Never guess or silently repair unknown/invalid values. Let the existing
        // semantic validator report them in the usual way.
        return value;
    }

    private static string FoldAccentAndCase(string text)
    {
        string decomposed = text.Normalize(NormalizationForm.FormD);
        StringBuilder builder = new(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToUpperInvariant(character));
            }
        }
        // Preserve word and clause boundaries, but collapse repeated spaces.
        return Regex.Replace(builder.ToString().Normalize(NormalizationForm.FormC), @"\s+", " ").Trim();
    }
}

public sealed record CatalogCanonicalizationChange(string AttributeName, string Before, string After);

public sealed record CatalogCanonicalizationResult(
    BlockInsertionRequest Request,
    IReadOnlyList<CatalogCanonicalizationChange> Changes)
{
    /// <summary>Source-backed omission instructions removed from spatial constraints.</summary>
    public IReadOnlyList<string> RemovedNonConstraints { get; init; } = Array.Empty<string>();
}
