using CadSemanticAssistant.Application.Geometry;
using Xunit;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadNlVisualActionQueueTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private const string Drawing = @"D:\TFM\CadSemanticAssistant-Test-v18a3.dwg";

    [Theory]
    [InlineData(CadNlVisualActionKind.Review)]
    [InlineData(CadNlVisualActionKind.Confirm)]
    [InlineData(CadNlVisualActionKind.Revise)]
    public void CorrectDrawingAndKind_AcceptsExactlyOnce(CadNlVisualActionKind kind)
    {
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, Action(kind), Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Accepted,
            queue.Take("doc-1", Drawing, kind, Now.AddSeconds(5), out CadNlVisualAction? action));
        Assert.NotNull(action);
        Assert.Equal(kind, action.Kind);
        Assert.Equal(CadNlPaletteRequestTakeStatus.Empty,
            queue.Take("doc-1", Drawing, kind, Now.AddSeconds(6), out _));
    }

    [Fact]
    public void RejectsWrongDocumentAndConsumesAction()
    {
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, Action(CadNlVisualActionKind.Review), Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.WrongDocument,
            queue.Take("doc-2", Drawing, CadNlVisualActionKind.Review, Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Empty,
            queue.Take("doc-1", Drawing, CadNlVisualActionKind.Review, Now, out _));
    }

    [Fact]
    public void RejectsRenamedDrawing()
    {
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, Action(CadNlVisualActionKind.Review), Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.WrongDocument,
            queue.Take("doc-1", @"D:\TFM\CadSemanticAssistant-Test-renamed.dwg",
                CadNlVisualActionKind.Review, Now, out _));
    }

    [Fact]
    public void RejectsExpiredAction()
    {
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, Action(CadNlVisualActionKind.Confirm), Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Expired,
            queue.Take("doc-1", Drawing, CadNlVisualActionKind.Confirm, Now.AddMinutes(2), out _));
    }

    [Fact]
    public void WrongActionKindNeverReused()
    {
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, Action(CadNlVisualActionKind.Review), Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.WrongDocument,
            queue.Take("doc-1", Drawing, CadNlVisualActionKind.Confirm, Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Empty,
            queue.Take("doc-1", Drawing, CadNlVisualActionKind.Review, Now, out _));
    }

    [Fact]
    public void DoesNotAcceptNonTestDrawing()
    {
        CadNlVisualActionQueue queue = new();
        Assert.False(queue.TryEnqueue("doc-1", @"D:\TFM\production.dwg",
            Action(CadNlVisualActionKind.Confirm), Now, out _));
    }

    [Fact]
    public void RejectsMissingOptionForReview()
    {
        CadNlVisualActionQueue queue = new();
        CadNlVisualAction action = new() { Kind = CadNlVisualActionKind.Review, SessionId = "a" };
        Assert.False(queue.TryEnqueue("doc-1", Drawing, action, Now, out _));
    }

    [Fact]
    public void RejectsDuplicatePendingAction()
    {
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, Action(CadNlVisualActionKind.Review), Now, out _));
        Assert.False(queue.TryEnqueue("doc-1", Drawing, Action(CadNlVisualActionKind.Confirm), Now, out _));
    }

    [Fact]
    public void CopiesAttributesRatherThanSharingMutableUiDictionary()
    {
        Dictionary<string, string?> inner = new() { ["HEIGHT"] = "12000" };
        Dictionary<string, IReadOnlyDictionary<string, string?>> outer = new() { ["key"] = inner };
        CadNlVisualAction action = new()
        {
            Kind = CadNlVisualActionKind.Review,
            SessionId = "a",
            OptionId = "ALT-001",
            AttributesByProposalKey = outer
        };
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, action, Now, out _));
        inner["HEIGHT"] = "99000";
        Assert.Equal(CadNlPaletteRequestTakeStatus.Accepted,
            queue.Take("doc-1", Drawing, CadNlVisualActionKind.Review, Now, out CadNlVisualAction? actual));
        Assert.Equal("12000", actual!.AttributesByProposalKey["key"]["HEIGHT"]);
    }

    [Fact]
    public void RejectsRevisionWithoutInstruction()
    {
        CadNlVisualActionQueue queue = new();
        Assert.False(queue.TryEnqueue("doc-1", Drawing, new CadNlVisualAction
        {
            Kind = CadNlVisualActionKind.Revise,
            SessionId = "session-1",
            RevisionText = " "
        }, Now, out _));
    }

    [Fact]
    public void RejectsOversizedRevision()
    {
        CadNlVisualActionQueue queue = new();
        Assert.False(queue.TryEnqueue("doc-1", Drawing, new CadNlVisualAction
        {
            Kind = CadNlVisualActionKind.Revise,
            SessionId = "session-1",
            RevisionText = new string('a', 501)
        }, Now, out _));
    }

    [Fact]
    public void RevisionCannotBeReplayedOnAnotherDocument()
    {
        CadNlVisualActionQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, Action(CadNlVisualActionKind.Revise),
            Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.WrongDocument,
            queue.Take("doc-2", Drawing, CadNlVisualActionKind.Revise, Now, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Empty,
            queue.Take("doc-1", Drawing, CadNlVisualActionKind.Revise, Now, out _));
    }

    private static CadNlVisualAction Action(CadNlVisualActionKind kind)
    {
        return new CadNlVisualAction
        {
            Kind = kind,
            SessionId = "session-1",
            OptionId = kind == CadNlVisualActionKind.Review ? "ALT-001" : null,
            RevisionText = kind == CadNlVisualActionKind.Revise ? "mejor debajo" : null
        };
    }
}
