using System.Globalization;
using System.Text.RegularExpressions;

namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Immediate, presentation-side preflight for catalog attribute inputs.
/// This is only UX validation; the domain validator and transaction writer
/// remain authoritative. Never treat a successful preflight as DWG approval.
/// </summary>
public static class CadNlPaletteAttributeInputValidator
{
    public static bool TryValidate(string name, string? value, string type,
        bool required, double? minimum, double? maximum,
        IReadOnlyList<string>? allowedValues, string? pattern, out string error)
    {
        error = string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            error = "Nombre de atributo inválido.";
            return false;
        }

        string trimmed = value?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            if (required)
            {
                error = $"{name} es obligatorio.";
                return false;
            }
            return true;
        }

        if (string.Equals(type, "string", StringComparison.OrdinalIgnoreCase))
        {
            if (allowedValues is { Count: > 0 } &&
                !allowedValues.Contains(trimmed, StringComparer.Ordinal))
            {
                error = $"{name} solo admite: {string.Join(", ", allowedValues)}.";
                return false;
            }
            if (!string.IsNullOrEmpty(pattern))
            {
                try
                {
                    if (!Regex.IsMatch(trimmed, pattern, RegexOptions.CultureInvariant,
                        TimeSpan.FromMilliseconds(200)))
                    {
                        error = $"{name} no cumple el formato requerido.";
                        return false;
                    }
                }
                catch (ArgumentException)
                {
                    error = $"No se puede validar el formato de {name}.";
                    return false;
                }
                catch (RegexMatchTimeoutException)
                {
                    error = $"La validación de {name} excedió el tiempo permitido.";
                    return false;
                }
            }
            return true;
        }

        if (string.Equals(type, "integer", StringComparison.OrdinalIgnoreCase))
        {
            if (!long.TryParse(trimmed, NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out long integer))
            {
                error = $"{name} debe ser un número entero válido (por ejemplo, 40).";
                return false;
            }
            if (minimum.HasValue && integer < minimum.Value ||
                maximum.HasValue && integer > maximum.Value)
            {
                error = RangeError(name, minimum, maximum);
                return false;
            }
            return true;
        }

        if (string.Equals(type, "number", StringComparison.OrdinalIgnoreCase))
        {
            if (!double.TryParse(trimmed, NumberStyles.Float,
                CultureInfo.InvariantCulture, out double number) || !double.IsFinite(number))
            {
                error = $"{name} debe ser un número válido (por ejemplo, 12000).";
                return false;
            }
            if (minimum.HasValue && number < minimum.Value ||
                maximum.HasValue && number > maximum.Value)
            {
                error = RangeError(name, minimum, maximum);
                return false;
            }
            return true;
        }

        error = $"No se reconoce el tipo del atributo {name}.";
        return false;
    }

    private static string RangeError(string name, double? minimum, double? maximum)
    {
        string lower = minimum?.ToString(CultureInfo.InvariantCulture) ?? "-∞";
        string upper = maximum?.ToString(CultureInfo.InvariantCulture) ?? "+∞";
        return $"{name} debe estar entre {lower} y {upper}.";
    }
}
