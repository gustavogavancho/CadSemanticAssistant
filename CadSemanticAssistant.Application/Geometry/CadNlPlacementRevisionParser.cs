using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// A deliberately bounded, deterministic follow-up grammar. It edits ONLY direction
/// and reference/inter-block spacing, preserving model, quantity, selection and attributes.
/// Unknown words are rejected instead of silently dropped. This is NOT a general LLM.
/// No CAD I/O, network calls or mutation of the previous request.
/// </summary>
public static class CadNlPlacementRevisionParser
{
    private const string Amount = @"(?<amount>\d+(?:\.\d+)?|un|una|uno|dos|tres|medio|media)";
    private const string Unit = @"\s*(?<unit>milimetros?|mm|centimetros?|cm|metros?|m)\b";
    private static readonly Regex Direction = new(
        @"\b(?:hacia\s+|a\s+|por\s+)?(?:la\s+)?(?<side>derecha|izquierda|arriba|abajo|debajo|encima)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex GapFirst = new(
        @"\b(?:con\s+|dejando\s+|manteniendo\s+|a\s+)?(?:una?\s+)?(?:separacion|distancia|espacio)\s+(?:de\s+)?" + Amount + Unit,
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex AmountFirst = new(
        @"\b(?:dejando|con|manteniendo)\s+" + Amount + Unit +
        @"(?:\s+de\s+(?:separacion|distancia|espacio))?",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex Filler = new(
        @"\b(?:mejor|por|favor|ponlo|pon|colocalo|coloca|muevelo|mueve|situalo|situa|" +
        @"cambialo|cambia|la|ubicacion|posicion|lado|de|del|a|el|lo|y|pero|ahora|" +
        @"que|sea|quede|dejalo|deja|quiero|prefiero|al|en|vez|otra|otra\s+vez)\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool TryApply(BlockInsertionRequest original, string? followUp,
        out BlockInsertionRequest? revised, out string explanation)
    {
        ArgumentNullException.ThrowIfNull(original);
        revised = null;
        if (original.Kind != CadInstructionKind.Insert || original.Placement is null ||
            !string.IsNullOrEmpty(original.Placement.ReferenceInstanceCode) &&
            original.Placement.Reference != PlacementReference.InstanceCode)
        {
            explanation = "La solicitud original no admite refinamiento seguro.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(followUp) || followUp.Length > 500)
        {
            explanation = "Introduce una modificación de dirección o separación (máximo 500 caracteres).";
            return false;
        }

        string text = Normalize(followUp);
        MatchCollection sides = Direction.Matches(text);
        RelativeDirection? newDirection = null;
        foreach (Match match in sides)
        {
            RelativeDirection direction = match.Groups["side"].Value switch
            {
                "derecha" => RelativeDirection.Right,
                "izquierda" => RelativeDirection.Left,
                "arriba" or "encima" => RelativeDirection.Above,
                "abajo" or "debajo" => RelativeDirection.Below,
                _ => RelativeDirection.Unresolved
            };
            if (newDirection.HasValue)
            {
                explanation = "Indica una sola dirección por turno.";
                return false;
            }
            newDirection = direction;
        }
        string remaining = Direction.Replace(text, " ");
        Match gapMatch = GapFirst.Match(remaining);
        if (!gapMatch.Success)
        {
            gapMatch = AmountFirst.Match(remaining);
        }
        double? newGap = null;
        if (gapMatch.Success)
        {
            string amountText = gapMatch.Groups["amount"].Value;
            double amount;
            if (amountText is "un" or "una" or "uno")
            {
                amount = 1;
            }
            else if (amountText == "dos")
            {
                amount = 2;
            }
            else if (amountText == "tres")
            {
                amount = 3;
            }
            else if (amountText is "medio" or "media")
            {
                amount = 0.5;
            }
            else if (!double.TryParse(amountText, NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out amount))
            {
                explanation = "La separación indicada no es un número válido.";
                return false;
            }
            double factor = gapMatch.Groups["unit"].Value switch
            {
                "m" or "metro" or "metros" => 1000,
                "cm" or "centimetro" or "centimetros" => 10,
                _ => 1
            };
            double mm = amount * factor;
            if (!double.IsFinite(mm) || mm is < 0 or > 20000)
            {
                explanation = "La separación debe estar entre 0 y 20000 mm.";
                return false;
            }
            newGap = mm;
            remaining = remaining.Remove(gapMatch.Index, gapMatch.Length);
        }
        remaining = Filler.Replace(remaining, " ");
        remaining = Regex.Replace(remaining, @"[\s\.,;:!?¿¡]+", string.Empty,
            RegexOptions.CultureInvariant);
        if (remaining.Length > 0)
        {
            explanation = "La revisión contiene requisitos no reconocidos: '" + remaining +
                "'. Solo se permite cambiar dirección y separación; no se han aplicado cambios.";
            return false;
        }
        if (!newDirection.HasValue && !newGap.HasValue)
        {
            explanation = "Especifica una nueva dirección o separación.";
            return false;
        }
        RelativeDirection directionResult = newDirection ?? original.Placement.Direction;
        double? gapResult = newGap ?? original.Placement.InterBlockSpacingMm;
        if (directionResult == original.Placement.Direction &&
            gapResult == original.Placement.InterBlockSpacingMm)
        {
            explanation = "La modificación no cambia ninguna restricción existente.";
            return false;
        }
        revised = new BlockInsertionRequest
        {
            OriginalText = original.OriginalText + " | REFINAMIENTO: " + followUp.Trim(),
            Kind = original.Kind,
            BlockName = original.BlockName,
            Quantity = original.Quantity,
            Attributes = new Dictionary<string, string?>(original.Attributes,
                StringComparer.OrdinalIgnoreCase),
            Placement = new PlacementSpecification
            {
                Reference = original.Placement.Reference,
                Direction = directionResult,
                ReferenceInstanceCode = original.Placement.ReferenceInstanceCode,
                InterBlockSpacingMm = gapResult,
                MinimumClearanceMm = original.Placement.MinimumClearanceMm,
                UnsupportedRequirements = original.Placement.UnsupportedRequirements.ToArray()
            }
        };
        explanation = "Nueva dirección: " + directionResult + "; separación: " +
            (gapResult?.ToString("0.###", CultureInfo.InvariantCulture) ?? "500 (predeterminada)") +
            " mm. Modelo, cantidad, referencia y atributos conservados.";
        return true;
    }

    private static string Normalize(string input)
    {
        string decomposed = input.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        StringBuilder builder = new(decomposed.Length);
        foreach (char character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(character);
            }
        }
        return Regex.Replace(builder.ToString(), @"(?<=\d),(?=\d)", ".",
            RegexOptions.CultureInvariant);
    }
}
