using CadSemanticAssistant.Application.Interaction;
using CadSemanticAssistant.Domain.Catalog;
using CadSemanticAssistant.Infrastructure.AI.OpenAI.NaturalLanguage;

namespace CadSemanticAssistant.Tests.NaturalLanguage;

public sealed class CatalogConstrainedPromptA2FTests
{
    [Fact]
    public void PromptIncludesActualAllowedValuesForEachAttribute()
    {
        BlockCatalog catalog = new()
        {
            CatalogItems =
            [
                new CatalogBlockDefinition
                {
                    BlockName = "BEACON_A",
                    Attributes =
                    [
                        new CatalogAttributeDefinition { Name = "MODE", Type = "enum", AllowedValues = ["Steady", "Flash"] },
                        new CatalogAttributeDefinition { Name = "COLOR", Type = "enum", AllowedValues = ["Red", "Green", "Amber"] },
                        new CatalogAttributeDefinition { Name = "PARENT_CODE", Type = "string" }
                    ]
                },
                new CatalogBlockDefinition
                {
                    BlockName = "OTHER",
                    Attributes = [new CatalogAttributeDefinition { Name = "MODE", Type = "enum", AllowedValues = ["Custom"] }]
                }
            ]
        };
        string prompt = OpenAiBlockInsertionIntentInterpreter.BuildPrompt(catalog, new InteractionContext());
        Assert.Contains("MODE: enum, allowedValues=[\"Steady\",\"Flash\"]", prompt);
        Assert.Contains("COLOR: enum, allowedValues=[\"Red\",\"Green\",\"Amber\"]", prompt);
        Assert.Contains("MODE: enum, allowedValues=[\"Custom\"]", prompt);
        Assert.Contains("PARENT_CODE: string", prompt);
        Assert.DoesNotContain("PARENT_CODE: string, allowedValues", prompt);
    }

    [Fact]
    public void PromptPreservesConservativeInterpretationRules()
    {
        string prompt = OpenAiBlockInsertionIntentInterpreter.BuildPrompt(new BlockCatalog(), new InteractionContext());
        Assert.Contains("Do not choose a value solely by eliminating a negated option", prompt);
        Assert.Contains("unsupported attribute constraints as original short phrases", prompt);
        Assert.Contains("omit that attribute and do not list the postponement as unsupported", prompt);
        Assert.Contains("Preserve unrelated", prompt);
        Assert.Contains("Do NOT invent coordinates", prompt);
        Assert.Contains("This output is NOT an insertion command", prompt);
    }
}
