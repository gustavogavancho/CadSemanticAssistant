using CadSemanticAssistant.Application.Geometry;
using Xunit;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadNlPaletteBusyStateTests
{
    [Fact]
    public void StartsIdleAndRejectsAnInvalidOperation()
    {
        CadNlPaletteBusyState state = new();
        Assert.False(state.IsBusy);
        Assert.Equal(CadNlPaletteBusyOperation.None, state.Current);
        Assert.False(state.TryBegin(CadNlPaletteBusyOperation.None));
        Assert.False(state.IsBusy);
    }

    [Theory]
    [InlineData(CadNlPaletteBusyOperation.Plan)]
    [InlineData(CadNlPaletteBusyOperation.Revise)]
    [InlineData(CadNlPaletteBusyOperation.Review)]
    [InlineData(CadNlPaletteBusyOperation.Confirm)]
    public void TracksTheActiveOperationAndPreventsDuplicates(CadNlPaletteBusyOperation operation)
    {
        CadNlPaletteBusyState state = new();
        Assert.True(state.TryBegin(operation));
        Assert.Equal(operation, state.Current);
        Assert.True(state.IsBusy);
        Assert.False(state.TryBegin(operation));
        Assert.False(state.TryBegin(CadNlPaletteBusyOperation.Confirm));
        Assert.Equal(operation, state.Complete());
        Assert.False(state.IsBusy);
        Assert.Equal(CadNlPaletteBusyOperation.None, state.Current);
    }

    [Fact]
    public void RecoversAfterARejectedReviewAndCanStartAgain()
    {
        CadNlPaletteBusyState state = new();
        Assert.True(state.TryBegin(CadNlPaletteBusyOperation.Review));
        Assert.Equal(CadNlPaletteBusyOperation.Review, state.Complete());
        Assert.True(state.TryBegin(CadNlPaletteBusyOperation.Review));
        Assert.Equal(CadNlPaletteBusyOperation.Review, state.Complete());
        Assert.Equal(CadNlPaletteBusyOperation.None, state.Complete());
    }
}
