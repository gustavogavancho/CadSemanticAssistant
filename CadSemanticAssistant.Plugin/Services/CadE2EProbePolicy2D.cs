using System.IO;

namespace CadSemanticAssistant.Plugin.Services;

/// <summary>Deliberate fault-injection probes for isolated DWG copies only.</summary>
public enum CadE2EProbeMode2D
{
    None = 0,
    StaleObstacle = 1,
    AbortAfterFirstAppend = 2
}

public static class CadE2EProbePolicy2D
{
    private const string RequiredPrefix = "CadSemanticAssistant-Test-E2E-";

    public static bool IsEligibleCopy(string? drawingName)
    {
        if (string.IsNullOrWhiteSpace(drawingName))
        {
            return false;
        }
        string name = Path.GetFileName(drawingName);
        return name.StartsWith(RequiredPrefix, StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase) &&
            name.Length > RequiredPrefix.Length + 4;
    }

    public static bool AbortAfterAppend(CadE2EProbeMode2D mode, int insertedCount) =>
        mode == CadE2EProbeMode2D.AbortAfterFirstAppend && insertedCount >= 1;
}
