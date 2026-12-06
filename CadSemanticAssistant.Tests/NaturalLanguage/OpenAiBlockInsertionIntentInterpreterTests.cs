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
    [Fact]
    public void NullAttributes_AreOmittedInsteadOfAddedAsKeys()
    {
        string json = """
        {"intent":"Insert","blockName":"BUTTON_STATION_A","quantity":1,
         "attributes":[{"name":"BUTTONS","value":"2"},
                       {"name":"FUNCTION","value":null},
                       {"name":"INSTANCE_CODE","value":null},
                       {"name":"PARENT_CODE","value":null}],
         "placement":{"reference":"None","direction":"None",
                      "referenceInstanceCode":null,"interBlockSpacingMm":null,
                      "minimumClearanceMm":null,"unsupportedRequirements":[]}}
        """;
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            json, "Inserta una botonera BUTTON_STATION_A con BUTTONS=2.");
        Assert.Single(request.Attributes);
        Assert.Equal("2", request.Attributes["BUTTONS"]);
        Assert.False(request.Attributes.ContainsKey("FUNCTION"));
        Assert.False(request.Attributes.ContainsKey("PARENT_CODE"));
        Assert.False(request.Attributes.ContainsKey("INSTANCE_CODE"));
    }

    [Fact]
    public void RelativeDirectionWithoutReference_MarksReferenceAsUnresolved()
    {
        string json = ValidJson.Replace("\"SelectedEntity\"", "\"None\"");
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            json, "Inserta un rack SC3 de 8000 mm y capacidad 15 a la derecha.");
        Assert.Equal(RelativeDirection.Right, request.Placement.Direction);
        Assert.Equal(PlacementReference.Unresolved, request.Placement.Reference);
    }

    [Fact]
    public void QuantityOutsideDomainRange_IsStillAnInsertIntent()
    {
        string json = ValidJson.Replace("\"quantity\":2", "\"quantity\":8");
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            json, "Inserta ocho racks SC2.");
        Assert.Equal(CadInstructionKind.Insert, request.Kind);
        Assert.Equal(8, request.Quantity);
        // SEM-005 belongs to the deterministic validator, not this parser.
    }

    [Fact]
    public void NullAndNonNullDuplicateAttribute_IsStillRejected()
    {
        string json = ValidJson.Replace(
            "{\"name\":\"HEIGHT\",\"value\":\"12000\"}",
            "{\"name\":\"HEIGHT\",\"value\":null},{\"name\":\"height\",\"value\":\"12000\"}");
        Assert.Throws<InvalidOperationException>(() =>
            OpenAiBlockInsertionIntentInterpreter.ParseResponse(json, "Inserta racks"));
    }

    [Fact]
    public void GenuineUnmappedRequirements_AreStillPreserved()
    {
        string json = ValidJson.Replace("\"unsupportedRequirements\":[]",
            "\"unsupportedRequirements\":[\"sin colisiones\",\"girado 45 grados\"]");
        BlockInsertionRequest request = OpenAiBlockInsertionIntentInterpreter.ParseResponse(
            json, "Inserta racks sin colisiones y girados 45 grados");
        Assert.Equal(2, request.Placement.UnsupportedRequirements.Count);
        Assert.Contains("sin colisiones", request.Placement.UnsupportedRequirements);
        Assert.Contains("girado 45 grados", request.Placement.UnsupportedRequirements);
    }

}
