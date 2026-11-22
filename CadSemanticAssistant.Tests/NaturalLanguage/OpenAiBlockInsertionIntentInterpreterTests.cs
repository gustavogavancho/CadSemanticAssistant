using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;

namespace CadSemanticAssistant.Tests.NaturalLanguage;

/// <summary>Pure parsing tests: no network, no API key and no AutoCAD installation.</summary>
public sealed class OpenAiBlockInsertionIntentInterpreterTests
{
    private const string ValidJson = """
    {
      "intent":"Insert", "blockName":"RACK_SC2_A", "quantity":2,
      "attributes":[{"name":"HEIGHT","value":"12000"},
                    {"name":"CAPACITY","value":"40"}],
      "placement":{"reference":"SelectedEntity","direction":"Right",
                   "referenceInstanceCode":null,
                   "interBlockSpacingMm":1500,
                   "minimumClearanceMm":3000,
                   "unsupportedRequirements":[]}
    }
    """;

    [Fact]
    public void ConvertsStructuredPayload_WithoutInventingCoordsOrHandles()
    {
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            ValidJson, "Inserta dos racks SC2 junto a esta máquina");
        Assert.Equal(CadInstructionKind.Insert, request.Kind);
        Assert.Equal(2, request.Quantity);
        Assert.Equal("RACK_SC2_A", request.BlockName);
        Assert.Equal("12000", request.Attributes["HEIGHT"]);
        Assert.Equal(RelativeDirection.Right, request.Placement.Direction);
        Assert.Equal(PlacementReference.SelectedEntity, request.Placement.Reference);
        Assert.Equal(1500d, request.Placement.InterBlockSpacingMm);
        Assert.Equal(3000d, request.Placement.MinimumClearanceMm);
        Assert.DoesNotContain("INSTANCE_CODE", request.Attributes.Keys);
    }

    [Fact]
    public void QueryIntent_RemainsQuery_NotInsertion()
    {
        string json = """
        {"intent":"Query","blockName":"","quantity":0,"attributes":[],
         "placement":{"reference":"None","direction":"None",
                      "referenceInstanceCode":null,"interBlockSpacingMm":null,
                      "minimumClearanceMm":null,"unsupportedRequirements":[]}}
        """;
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            json, "¿Cuántos racks SC2 hay?");
        Assert.Equal(CadInstructionKind.Query, request.Kind);
    }

    [Fact]
    public void UnrecognizedSpatialConstraint_IsPreserved()
    {
        string json = ValidJson.Replace("\"unsupportedRequirements\":[]",
            "\"unsupportedRequirements\":[\"junto a la pared norte\"]");
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            json, "Inserta dos racks junto a la pared norte");
        Assert.Contains("junto a la pared norte", request.Placement.UnsupportedRequirements);
    }

    [Fact]
    public void DuplicateCaseVariantAttributes_AreRejected()
    {
        string json = ValidJson.Replace("\"CAPACITY\"", "\"height\"");
        Assert.Throws<InvalidOperationException>(() =>
            OpenAiBlockInsertionIntentInterpreter.ParseResponse(json, "Inserta racks"));
    }

    [Fact]
    public void UnknownDirection_IsNotTreatedAsNoConstraint()
    {
        string json = ValidJson.Replace("\"Right\"", "\"Diagonal\"");
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            json, "Inserta diagonalmente");
        Assert.Equal(RelativeDirection.Unresolved, request.Placement.Direction);
    }
}
