using System;
using System.Collections.Generic;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;

namespace CadSemanticAssistant.Tests.NaturalLanguage;

/// <summary>Pure .NET tests; no network, API key, or AutoCAD host required.</summary>
public sealed class CatalogAttributeValueCanonicalizerTests
{
    [Theory]
    [InlineData("COLOR", "verde", "Green")]
    [InlineData("COLOR", "rojo", "Red")]
    [InlineData("COLOR", "ámbar", "Amber")]
    [InlineData("COLOR", " ÁMBAR ", "Amber")]
    [InlineData("COLOR", "green", "Green")]
    [InlineData("MODE", "fija", "Steady")]
    [InlineData("MODE", "intermitente", "Flash")]
    [InlineData("MODE", "PARPADEANTE", "Flash")]
    [InlineData("MODE", "steady", "Steady")]
    [InlineData("MODE", "Flash", "Flash")]
    public void NormalizesExplicitKnownValuesOnly(string name, string input, string expected)
    {
        BlockInsertionRequest request = MakeRequest("BEACON_A", new Dictionary<string, string?>
        {
            [name] = input
        });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());

        Assert.Equal(expected, result.Request.Attributes[name]);
        Assert.Equal(input == expected ? 0 : 1, result.Changes.Count);
    }

    [Theory]
    [InlineData("COLOR", "azul")]
    [InlineData("MODE", "pulsante multicolor")]
    [InlineData("MODE", "pulsada")]
    public void DoesNotInventCanonicalValuesForUnknownTerms(string name, string input)
    {
        BlockInsertionRequest request = MakeRequest("BEACON_A", new Dictionary<string, string?> { [name] = input });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Same(request, result.Request);
        Assert.Equal(input, result.Request.Attributes[name]);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void RepairsFiveObservedFields_WithoutTouchingReferenceOrOriginalRequest()
    {
        BlockInsertionRequest request = MakeRequest("BEACON_A", new Dictionary<string, string?>
        {
            ["COLOR"] = "ámbar",
            ["MODE"] = "intermitente",
            ["PARENT_CODE"] = "MA-005"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Equal("Amber", result.Request.Attributes["COLOR"]);
        Assert.Equal("Flash", result.Request.Attributes["MODE"]);
        Assert.Equal("MA-005", result.Request.Attributes["PARENT_CODE"]);
        Assert.Equal("ámbar", request.Attributes["COLOR"]);
        Assert.Same(request.Placement, result.Request.Placement);
        Assert.Equal(request.OriginalText, result.Request.OriginalText);
        Assert.Collection(result.Changes,
            first => { Assert.Equal("COLOR", first.AttributeName); Assert.Equal("ámbar", first.Before); Assert.Equal("Amber", first.After); },
            second => { Assert.Equal("MODE", second.AttributeName); Assert.Equal("intermitente", second.Before); Assert.Equal("Flash", second.After); });
    }

    [Fact]
    public void DoesNotAddMissingAttributes()
    {
        BlockInsertionRequest request = MakeRequest("BEACON_A", new Dictionary<string, string?>
        {
            ["COLOR"] = "verde"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Single(result.Request.Attributes);
        Assert.False(result.Request.Attributes.ContainsKey("MODE"));
    }

    [Fact]
    public void DoesNotChangeUnrelatedFreeTextFields()
    {
        BlockInsertionRequest request = MakeRequest("BEACON_A", new Dictionary<string, string?>
        {
            ["COLOR"] = "rojo",
            ["PARENT_CODE"] = "ma-003",
            ["CUSTOM"] = "fija"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Equal("ma-003", result.Request.Attributes["PARENT_CODE"]);
        Assert.Equal("fija", result.Request.Attributes["CUSTOM"]);
        Assert.Single(result.Changes);
    }

    [Fact]
    public void CatalogMustActuallyPermitTargetValue()
    {
        BlockCatalog redOnlyCatalog = new()
        {
            CatalogItems =
            [
                new CatalogBlockDefinition
                {
                    BlockName = "BEACON_A",
                    Attributes = [new CatalogAttributeDefinition { Name = "COLOR", AllowedValues = ["Red"] }]
                }
            ]
        };
        BlockInsertionRequest request = MakeRequest("BEACON_A", new Dictionary<string, string?>
        {
            ["COLOR"] = "verde"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, redOnlyCatalog);
        Assert.Same(request, result.Request);
        Assert.Equal("verde", result.Request.Attributes["COLOR"]);
    }

    [Fact]
    public void DifferentBlockDoesNotInheritBeaconAliases()
    {
        BlockInsertionRequest request = MakeRequest("RACK_SC2_A", new Dictionary<string, string?>
        {
            ["COLOR"] = "rojo"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Same(request, result.Request);
    }

    [Fact]
    public void UnknownBlockIsNeverModified()
    {
        BlockInsertionRequest request = MakeRequest("FUTURE_BLOCK", new Dictionary<string, string?>
        {
            ["COLOR"] = "rojo"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Same(request, result.Request);
    }

    [Theory]
    [InlineData(CadInstructionKind.Query)]
    [InlineData(CadInstructionKind.Unsupported)]
    public void NonInsertionIntentsStayUnchanged(CadInstructionKind kind)
    {
        BlockInsertionRequest request = new()
        {
            Kind = kind,
            BlockName = "BEACON_A",
            Attributes = new Dictionary<string, string?> { ["COLOR"] = "verde" }
        };
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Same(request, result.Request);
    }

    [Fact]
    public void CanonicalizesOtherCatalogEnumsOnlyByTheirExactAllowedCase()
    {
        BlockInsertionRequest request = MakeRequest("BUTTON_STATION_A", new Dictionary<string, string?>
        {
            ["FUNCTION"] = "reset"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.Equal("Reset", result.Request.Attributes["FUNCTION"]);
        Assert.Single(result.Changes);
    }

    [Fact]
    public void CaseInsensitiveAttributeNamePreservesOriginalKey()
    {
        BlockInsertionRequest request = MakeRequest("BEACON_A", new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["color"] = "rojo"
        });
        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(request, Catalog());
        Assert.True(result.Request.Attributes.ContainsKey("color"));
        Assert.Equal("Red", result.Request.Attributes["color"]);
    }

    private static BlockInsertionRequest MakeRequest(string blockName, IReadOnlyDictionary<string, string?> attributes)
    {
        return new BlockInsertionRequest
        {
            Kind = CadInstructionKind.Insert,
            BlockName = blockName,
            Quantity = 1,
            OriginalText = "Instrucción de prueba",
            Attributes = attributes,
            Placement = new PlacementSpecification()
        };
    }

    private static BlockCatalog Catalog()
    {
        return new BlockCatalog
        {
            CatalogItems =
            [
                new CatalogBlockDefinition
                {
                    BlockName = "BEACON_A",
                    Attributes =
                    [
                        new CatalogAttributeDefinition { Name = "COLOR", AllowedValues = ["Amber", "Green", "Red"] },
                        new CatalogAttributeDefinition { Name = "MODE", AllowedValues = ["Steady", "Flash"] },
                        new CatalogAttributeDefinition { Name = "PARENT_CODE" }
                    ]
                },
                new CatalogBlockDefinition
                {
                    BlockName = "RACK_SC2_A",
                    Attributes = [new CatalogAttributeDefinition { Name = "HEIGHT" }]
                },
                new CatalogBlockDefinition
                {
                    BlockName = "BUTTON_STATION_A",
                    Attributes = [new CatalogAttributeDefinition { Name = "FUNCTION", AllowedValues = ["Reset", "StartStop", "Acknowledge"] }]
                }
            ]
        };
    }
}
