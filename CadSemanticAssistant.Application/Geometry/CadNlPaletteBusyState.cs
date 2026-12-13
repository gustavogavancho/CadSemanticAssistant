namespace CadSemanticAssistant.Application.Geometry;

/// <summary>
/// Represents a single in-flight palette operation. The palette uses this to
/// prevent duplicate submissions while AutoCAD processes its fixed commands.
/// No timer-based completion is inferred: only a command result releases it.
/// </summary>
public enum CadNlPaletteBusyOperation
{
    None,
    Plan,
    Revise,
    Review,
    Confirm
}

public sealed class CadNlPaletteBusyState
{
    public CadNlPaletteBusyOperation Current { get; private set; }
    public bool IsBusy => Current != CadNlPaletteBusyOperation.None;

    public bool TryBegin(CadNlPaletteBusyOperation next)
    {
        if (next == CadNlPaletteBusyOperation.None || IsBusy)
        {
            return false;
        }
        Current = next;
        return true;
    }

    public CadNlPaletteBusyOperation Complete()
    {
        CadNlPaletteBusyOperation previous = Current;
        Current = CadNlPaletteBusyOperation.None;
        return previous;
    }
}
