using CadSemanticAssistant.Application.Geometry;
using Xunit;

namespace CadSemanticAssistant.Tests.Geometry;

public sealed class CadNlPaletteAttributeInputValidatorTests
{
    [Theory]
    [InlineData("sa")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("12,000")]
    [InlineData(" ")]
    public void HeightRejectsNonNumericAndBlankValues(string value)
    {
        bool valid = CadNlPaletteAttributeInputValidator.TryValidate(
            "HEIGHT", value, "number", true, 8000, 18000,
            null, null, out string error);

        Assert.False(valid);
        Assert.Contains("HEIGHT", error);
    }

    [Theory]
    [InlineData("7999")]
    [InlineData("18001")]
    public void HeightRejectsOutOfRangeValues(string value)
    {
        bool valid = CadNlPaletteAttributeInputValidator.TryValidate(
            "HEIGHT", value, "number", true, 8000, 18000,
            null, null, out string error);

        Assert.False(valid);
        Assert.Contains("8000", error);
        Assert.Contains("18000", error);
    }

    [Theory]
    [InlineData("8000")]
    [InlineData("12000")]
    [InlineData("18000")]
    public void HeightAcceptsValidValues(string value)
    {
        Assert.True(CadNlPaletteAttributeInputValidator.TryValidate(
            "HEIGHT", value, "number", true, 8000, 18000,
            null, null, out string error));
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData("40.0")]
    [InlineData("abc")]
    [InlineData("61")]
    [InlineData("0")]
    public void CapacityRejectsInvalidIntegers(string value)
    {
        Assert.False(CadNlPaletteAttributeInputValidator.TryValidate(
            "CAPACITY", value, "integer", true, 1, 60,
            null, null, out _));
    }

    [Fact]
    public void CapacityAcceptsIntegerWithinRange()
    {
        Assert.True(CadNlPaletteAttributeInputValidator.TryValidate(
            "CAPACITY", "40", "integer", true, 1, 60,
            null, null, out _));
    }

    [Fact]
    public void InvalidAllowedValueIsRejected()
    {
        Assert.False(CadNlPaletteAttributeInputValidator.TryValidate(
            "MODE", "Intermitente", "string", true, null, null,
            ["Steady", "Flash"], null, out string error));
        Assert.Contains("Steady", error);
    }

    [Fact]
    public void OptionalBlankAttributeIsAccepted()
    {
        Assert.True(CadNlPaletteAttributeInputValidator.TryValidate(
            "LABEL", "", "string", false, null, null,
            null, null, out _));
    }

    [Fact]
    public void RequiredBlankAttributeIsRejected()
    {
        Assert.False(CadNlPaletteAttributeInputValidator.TryValidate(
            "PARENT_CODE", "", "string", true, null, null,
            null, null, out _));
    }

    [Fact]
    public void PatternMismatchIsRejected()
    {
        Assert.False(CadNlPaletteAttributeInputValidator.TryValidate(
            "CODE", "bad", "string", true, null, null,
            null, "^[A-Z]{2}-[0-9]{3}$", out _));
    }

    [Fact]
    public void UnknownAttributeTypeFailsClosed()
    {
        Assert.False(CadNlPaletteAttributeInputValidator.TryValidate(
            "X", "1", "boolean", true, null, null,
            null, null, out _));
    }
}
