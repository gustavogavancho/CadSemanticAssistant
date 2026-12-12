using System;
using System.Collections.Generic;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Domain.Insertions;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;

namespace CadSemanticAssistant.Tests.NaturalLanguage;

/// <summary>
/// A2D retrospective regression cases and conservative safety guards.
/// These tests use observed A2C failures for diagnosis; they are NOT an
/// independent evaluation or evidence of improved out-of-sample accuracy.
/// No OpenAI calls or AutoCAD host are required.
/// </summary>
public sealed class CatalogAttributeValueCanonicalizerA2DTests
{
    [Theory]
    [InlineData("emisión constante", "Steady")]     // RG-011
    [InlineData("destello parpadeante", "Flash")]   // RG-012
    [InlineData("señal continua", "Steady")]        // RG-013
    [InlineData("parpadea", "Flash")]                // RG-018
    [InlineData("luz fija", "Steady")]               // RG-033
    [InlineData("  emisión   constante  ", "Steady")]
    [InlineData("EMISION CONSTANTE", "Steady")]
    [InlineData("luz continua", "Steady")]
    [InlineData("luz intermitente", "Flash")]
    [InlineData("parpadeando", "Flash")]
    [InlineData("parpadeo", "Flash")]
    public void NormalizesExactPositiveModePhrases(string source, string expected)
    {
        BlockInsertionRequest original = Request(
            "BEACON_A", "Instrucción de prueba", new Dictionary<string, string?>
            {
                ["MODE"] = source
            });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Equal(expected, result.Request.Attributes["MODE"]);
        Assert.Equal(source, original.Attributes["MODE"]);
        Assert.Single(result.Changes);
        Assert.Empty(result.RemovedNonConstraints);
    }

    [Theory]
    [InlineData("sin emisión constante")]
    [InlineData("no parpadea")]
    [InlineData("no luz fija")]
    [InlineData("destello parpadeante y sirena")]
    [InlineData("emisión constante o parpadeante")]
    [InlineData("parpadea muy rápido")]
    [InlineData("fijo no")]
    [InlineData("modo especial desconocido")]
    public void LeavesUnknownOrNegatedPhrasesUnchanged(string source)
    {
        BlockInsertionRequest original = Request(
            "BEACON_A", "Instrucción de prueba", new Dictionary<string, string?>
            {
                ["MODE"] = source
            });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Same(original, result.Request);
        Assert.Equal(source, result.Request.Attributes["MODE"]);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public void Rg024ExplicitlyUnspecifiedColorIsNotAConstraint()
    {
        BlockInsertionRequest original = Request(
            "BEACON_A",
            "Coloca BEACON_A con modo intermitente, pero deja pendiente el color.",
            new Dictionary<string, string?> { ["MODE"] = "Flash" },
            new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Left,
                ReferenceInstanceCode = null,
                InterBlockSpacingMm = 250,
                MinimumClearanceMm = 500,
                UnsupportedRequirements = ["deja pendiente el color"]
            });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Empty(result.Request.Placement.UnsupportedRequirements);
        Assert.Single(result.RemovedNonConstraints);
        Assert.Equal("deja pendiente el color", result.RemovedNonConstraints[0]);
        Assert.Empty(result.Changes);
        Assert.False(result.Request.Attributes.ContainsKey("COLOR"));
        Assert.Equal("Flash", result.Request.Attributes["MODE"]);
        Assert.Equal(PlacementReference.SelectedEntity, result.Request.Placement.Reference);
        Assert.Equal(RelativeDirection.Left, result.Request.Placement.Direction);
        Assert.Equal(250d, result.Request.Placement.InterBlockSpacingMm);
        Assert.Equal(500d, result.Request.Placement.MinimumClearanceMm);
        Assert.Single(original.Placement.UnsupportedRequirements);
    }

    [Fact]
    public void RemovesOnlyExactOmissionAndPreservesRealUnsupportedRequirements()
    {
        BlockInsertionRequest original = Request(
            "BEACON_A",
            "Inserta BEACON_A girada 90 grados, pero deja pendiente el color.",
            new Dictionary<string, string?>(),
            new PlacementSpecification
            {
                UnsupportedRequirements = ["girada 90 grados", "deja pendiente el color", "en la capa SEGURIDAD"]
            });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Equal(new[] { "girada 90 grados", "en la capa SEGURIDAD" }, result.Request.Placement.UnsupportedRequirements);
        Assert.Single(result.RemovedNonConstraints);
        Assert.Empty(result.Request.Attributes);
    }

    [Theory]
    [InlineData("Coloca BEACON_A con modo intermitente, pero NO deja pendiente el color.")]
    [InlineData("Coloca BEACON_A; no deja pendiente el color.")]
    [InlineData("Coloca BEACON_A y después no deja pendiente el color.")]
    [InlineData("Coloca BEACON_A con modo intermitente.")]
    public void DoesNotSuppressMarkerWithoutAffirmativeOriginalInstruction(string utterance)
    {
        BlockInsertionRequest original = Request(
            "BEACON_A", utterance,
            new Dictionary<string, string?> { ["MODE"] = "Flash" },
            new PlacementSpecification { UnsupportedRequirements = ["deja pendiente el color"] });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Same(original, result.Request);
        Assert.Single(result.Request.Placement.UnsupportedRequirements);
        Assert.Empty(result.RemovedNonConstraints);
    }

    [Fact]
    public void NeverDiscardsOmissionMarkerWhenColorAttributeAlreadyExists()
    {
        BlockInsertionRequest original = Request(
            "BEACON_A", "Coloca BEACON_A; deja pendiente el color.",
            new Dictionary<string, string?> { ["COLOR"] = "Red" },
            new PlacementSpecification { UnsupportedRequirements = ["deja pendiente el color"] });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Same(original, result.Request);
        Assert.Single(result.Request.Placement.UnsupportedRequirements);
    }

    [Fact]
    public void DoesNotDiscardOmissionMarkerForUnrelatedBlock()
    {
        BlockInsertionRequest original = Request(
            "RACK_SC2_A", "Coloca RACK_SC2_A; deja pendiente el color.",
            new Dictionary<string, string?>(),
            new PlacementSpecification { UnsupportedRequirements = ["deja pendiente el color"] });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Same(original, result.Request);
    }

    [Fact]
    public void CatalogDoesNotPermitRequestedMode_NoMappingOccurs()
    {
        BlockCatalog onlyFlash = new()
        {
            CatalogItems =
            [
                new CatalogBlockDefinition
                {
                    BlockName = "BEACON_A",
                    Attributes = [new CatalogAttributeDefinition { Name = "MODE", AllowedValues = ["Flash"] }]
                }
            ]
        };
        BlockInsertionRequest original = Request("BEACON_A", "emisión constante",
            new Dictionary<string, string?> { ["MODE"] = "emisión constante" });

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, onlyFlash);

        Assert.Same(original, result.Request);
    }

    [Theory]
    [InlineData(CadInstructionKind.Query)]
    [InlineData(CadInstructionKind.Unsupported)]
    public void DoesNotChangeNonInsertIntentOrItsRequirements(CadInstructionKind kind)
    {
        BlockInsertionRequest original = new()
        {
            Kind = kind,
            BlockName = "BEACON_A",
            OriginalText = "Deja pendiente el color.",
            Attributes = new Dictionary<string, string?> { ["MODE"] = "emisión constante" },
            Placement = new PlacementSpecification { UnsupportedRequirements = ["deja pendiente el color"] }
        };

        CatalogCanonicalizationResult result = CatalogAttributeValueCanonicalizer.Normalize(original, Catalog());

        Assert.Same(original, result.Request);
    }

    private static BlockInsertionRequest Request(
        string blockName,
        string instruction,
        IReadOnlyDictionary<string, string?> attributes,
        PlacementSpecification? placement = null)
    {
        return new BlockInsertionRequest
        {
            Kind = CadInstructionKind.Insert,
            BlockName = blockName,
            Quantity = 1,
            OriginalText = instruction,
            Attributes = attributes,
            Placement = placement ?? new PlacementSpecification()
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
                        new CatalogAttributeDefinition { Name = "MODE", AllowedValues = ["Steady", "Flash"] },
                        new CatalogAttributeDefinition { Name = "COLOR", AllowedValues = ["Amber", "Green", "Red"] },
                        new CatalogAttributeDefinition { Name = "PARENT_CODE" }
                    ]
                },
                new CatalogBlockDefinition
                {
                    BlockName = "RACK_SC2_A",
                    Attributes = [new CatalogAttributeDefinition { Name = "HEIGHT" }]
                }
            ]
        };
    }
}
