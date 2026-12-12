using CadSemanticAssistant.Application.Geometry;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadNlPaletteRequestQueueTests
{
    private static readonly DateTimeOffset Time = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private const string Drawing = @"D:\repos\TFM\CadSemanticAssistant-Test-v18a2.dwg";

    [Fact]
    public void AcceptsEligibleCopyAndPreservesOriginalText()
    {
        CadNlPaletteRequestQueue queue = new();
        const string instruction = "Inserta bloque;\\n_NOT_A_COMMAND";
        Assert.True(queue.TryEnqueue("doc-1", Drawing, instruction, Time, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Accepted,
            queue.Take("doc-1", Drawing, Time.AddSeconds(1), out string? actual));
        Assert.Equal(instruction, actual);
    }

    [Fact]
    public void AlwaysSendsOnlyConstantCommand()
    {
        Assert.Equal("CSA_INSERT_NL\n", CadNlPaletteRequestQueue.AutoCadCommandText);
        Assert.DoesNotContain("Inserta", CadNlPaletteRequestQueue.AutoCadCommandText);
    }

    [Theory]
    [InlineData("Original.dwg")]
    [InlineData("CadSemanticAssistant-Test.dwg")]
    [InlineData("CadSemanticAssistant-Test-example.dxf")]
    [InlineData("")]
    public void RejectsUnauthorizedFiles(string name)
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.False(queue.TryEnqueue("doc-1", name, "Inserta un rack", Time, out _));
    }

    [Fact]
    public void RejectsMissingDocumentIdentity()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.False(queue.TryEnqueue(null, Drawing, "Insert", Time, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsEmptyInstruction(string text)
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.False(queue.TryEnqueue("doc-1", Drawing, text, Time, out _));
    }

    [Fact]
    public void RejectsOversizedInstruction()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.False(queue.TryEnqueue("doc-1", Drawing, new string('a', 3001), Time, out _));
    }

    [Fact]
    public void RejectsDuplicatePendingRequests()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "Primera", Time, out _));
        Assert.False(queue.TryEnqueue("doc-1", Drawing, "Segunda", Time.AddSeconds(1), out _));
    }

    [Fact]
    public void ConsumesRequestExactlyOnce()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "Única", Time, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Accepted,
            queue.Take("doc-1", Drawing, Time.AddSeconds(1), out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Empty,
            queue.Take("doc-1", Drawing, Time.AddSeconds(2), out string? remaining));
        Assert.Null(remaining);
    }

    [Fact]
    public void RejectsCrossDocumentAndDiscardsPendingRequest()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "Insert", Time, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.WrongDocument,
            queue.Take("doc-2", Drawing, Time.AddSeconds(1), out string? instruction));
        Assert.Null(instruction);
        Assert.Equal(CadNlPaletteRequestTakeStatus.Empty,
            queue.Take("doc-1", Drawing, Time.AddSeconds(2), out _));
    }

    [Fact]
    public void RejectsDrawingRename()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "Insert", Time, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.WrongDocument,
            queue.Take("doc-1", @"D:\repos\TFM\CadSemanticAssistant-Test-Other.dwg",
                Time.AddSeconds(1), out _));
    }

    [Fact]
    public void RejectsExpiredRequests()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "Insert", Time, out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Expired,
            queue.Take("doc-1", Drawing, Time.AddMinutes(2), out _));
    }

    [Fact]
    public void AcceptsNextRequestAfterExpiration()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "First", Time, out _));
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "Second", Time.AddMinutes(3), out _));
        Assert.Equal(CadNlPaletteRequestTakeStatus.Accepted,
            queue.Take("doc-1", Drawing, Time.AddMinutes(3).AddSeconds(1), out string? result));
        Assert.Equal("Second", result);
    }

    [Fact]
    public void CanDiscardPendingRequest()
    {
        CadNlPaletteRequestQueue queue = new();
        Assert.True(queue.TryEnqueue("doc-1", Drawing, "First", Time, out _));
        queue.Discard();
        Assert.Equal(CadNlPaletteRequestTakeStatus.Empty,
            queue.Take("doc-1", Drawing, Time.AddSeconds(1), out _));
    }
}
