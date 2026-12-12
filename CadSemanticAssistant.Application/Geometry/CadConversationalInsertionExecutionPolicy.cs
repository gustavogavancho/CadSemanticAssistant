namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Defense-in-depth eligibility check for experimental natural-language DWG writes.
/// The host must also retain the existing explicit approval and transactional gates.
/// </summary>
public static class CadConversationalInsertionExecutionPolicy
{
    public static bool IsEligibleCopy(string? drawingName)
    {
        if (string.IsNullOrWhiteSpace(drawingName) ||
            !string.Equals(Path.GetExtension(drawingName), ".dwg", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        string name = Path.GetFileNameWithoutExtension(drawingName);
        const string prefix = "CadSemanticAssistant-Test-";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length > prefix.Length;
    }
}
