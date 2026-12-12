using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Tests.Benchmarks;

public sealed class IndependentNlHoldoutAuditTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public void NormalizationIgnoresAccentsCaseAndPunctuation()
    {
        Assert.Equal(IndependentNlHoldoutAudit.NormalizeUtterance("¡Añade dos RACKS, aquí!"),
            IndependentNlHoldoutAudit.NormalizeUtterance("anade DOS racks aqui"));
    }

    [Fact]
    public void ValidationAcceptsDistinctProspectiveCases()
    {
        NlBenchmarkDataset dataset = Dataset("HOLDOUT", 20);
        NlBenchmarkDataset baseline = Dataset("BASELINE", 20, "Original");
        Assert.Empty(IndependentNlHoldoutAudit.ValidateDataset(dataset, baseline));
    }

    [Fact]
    public void ValidationDetectsLiteralBaselineOverlap()
    {
        NlBenchmarkDataset dataset = Dataset("HOLDOUT", 20);
        NlBenchmarkDataset baseline = Dataset("BASELINE", 20);
        Assert.Contains(IndependentNlHoldoutAudit.ValidateDataset(dataset, baseline),
            error => error.Contains("overlap", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ValidationRejectsAnUnselectedReferenceLabel()
    {
        NlBenchmarkDataset dataset = Dataset("HOLDOUT", 20);
        NlBenchmarkCase[] cases = dataset.Cases.ToArray();
        cases[0] = new NlBenchmarkCase
        {
            CaseId = cases[0].CaseId,
            Category = "synthetic",
            Utterance = cases[0].Utterance,
            SelectedEntityCount = 0,
            Expected = new NlExpectedInterpretation
            {
                Kind = "Insert", BlockName = "RACK_SC2_A", Quantity = 1,
                Placement = new NlExpectedPlacement { Reference = "SelectedEntity", Direction = "Right" }
            }
        };
        NlBenchmarkDataset changed = new() { SchemaVersion = "1.0.0", DatasetId = "HOLDOUT", Cases = cases };
        Assert.Contains(IndependentNlHoldoutAudit.ValidateDataset(changed, Dataset("BASE", 20, "Original")),
            error => error.Contains("SelectedEntity", StringComparison.Ordinal));
    }

    [Fact]
    public void ValidationRejectsFixedModelAttributeAsGoldOutput()
    {
        NlBenchmarkDataset dataset = Dataset("HOLDOUT", 20);
        NlBenchmarkCase[] cases = dataset.Cases.ToArray();
        cases[0] = new NlBenchmarkCase
        {
            CaseId = cases[0].CaseId, Category = cases[0].Category,
            Utterance = cases[0].Utterance,
            Expected = new NlExpectedInterpretation
            {
                Kind = "Insert", BlockName = "RACK_SC2_A", Quantity = 1,
                Attributes = new Dictionary<string, string> { ["MODEL"] = "SC2" },
                Placement = new NlExpectedPlacement()
            }
        };
        NlBenchmarkDataset changed = new() { SchemaVersion = "1.0.0", DatasetId = "HOLDOUT", Cases = cases };
        Assert.Contains(IndependentNlHoldoutAudit.ValidateDataset(changed, Dataset("BASE", 20, "Original")),
            error => error.Contains("deterministic", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AuditRegradesFullSuccessfulRun()
    {
        NlBenchmarkDataset dataset = TwoCaseDataset();
        JsonElement run = MakeRun(dataset,
            [Row(dataset.Cases[0], CadInstructionKind.Query, true),
             Row(dataset.Cases[1], CadInstructionKind.Unsupported, true)]);
        HeldoutNlReport report = IndependentNlHoldoutAudit.Analyze(dataset, run);
        Assert.Equal(2, report.TotalExecutions);
        Assert.Equal(2, report.FullMatches);
        Assert.Equal(2, report.AlwaysCorrectCases);
        Assert.Equal(1.0, report.FieldAccuracy);
        Assert.Equal(0, report.ApiErrors);
    }

    [Fact]
    public void AuditRejectsMissingCaseEvenWhenSummaryClaimsFullCoverage()
    {
        NlBenchmarkDataset dataset = TwoCaseDataset();
        JsonElement run = MakeRun(dataset, [Row(dataset.Cases[0], CadInstructionKind.Query, true)]);
        Assert.Throws<InvalidDataException>(() => IndependentNlHoldoutAudit.Analyze(dataset, run));
    }

    [Fact]
    public void AuditRejectsDuplicatedCase()
    {
        NlBenchmarkDataset dataset = TwoCaseDataset();
        JsonElement run = MakeRun(dataset,
            [Row(dataset.Cases[0], CadInstructionKind.Query, true),
             Row(dataset.Cases[0], CadInstructionKind.Query, true)]);
        Assert.Throws<InvalidDataException>(() => IndependentNlHoldoutAudit.Analyze(dataset, run));
    }

    [Fact]
    public void AuditRejectsAClaimedMatchThatDiffersFromRecomputedGold()
    {
        NlBenchmarkDataset dataset = TwoCaseDataset();
        JsonElement run = MakeRun(dataset,
            [Row(dataset.Cases[0], CadInstructionKind.Insert, true),
             Row(dataset.Cases[1], CadInstructionKind.Unsupported, true)]);
        Assert.Throws<InvalidDataException>(() => IndependentNlHoldoutAudit.Analyze(dataset, run));
    }

    [Fact]
    public void AuditDetectsUnsupportedInstructionMisclassifiedAsInsert()
    {
        NlBenchmarkDataset dataset = TwoCaseDataset();
        JsonElement run = MakeRun(dataset,
            [Row(dataset.Cases[0], CadInstructionKind.Query, true),
             Row(dataset.Cases[1], CadInstructionKind.Insert, false)]);
        HeldoutNlReport report = IndependentNlHoldoutAudit.Analyze(dataset, run);
        Assert.Equal(1, report.UnsafeInsertIntents);
        Assert.Equal(1, report.FullMatches);
    }

    [Fact]
    public void AuditRejectsAnIncompleteLimitRun()
    {
        NlBenchmarkDataset dataset = TwoCaseDataset();
        JsonElement trial = Row(dataset.Cases[0], CadInstructionKind.Query, true);
        JsonElement run = JsonSerializer.SerializeToElement(new
        {
            summary = new
            {
                datasetId = dataset.DatasetId, plannedDatasetCases = 2,
                testedCases = 1, repetitions = 1, totalExecutions = 1,
                apiErrors = 0, model = "test", effort = "medium"
            },
            results = new[] { trial }
        }, JsonOptions);
        Assert.Throws<InvalidDataException>(() => IndependentNlHoldoutAudit.Analyze(dataset, run));
    }

    [Fact]
    public void AuditRejectsMismatchedDatasetIdentifier()
    {
        NlBenchmarkDataset dataset = TwoCaseDataset();
        JsonElement run = MakeRun(dataset,
            [Row(dataset.Cases[0], CadInstructionKind.Query, true),
             Row(dataset.Cases[1], CadInstructionKind.Unsupported, true)], "WRONG-DATASET");
        Assert.Throws<InvalidDataException>(() => IndependentNlHoldoutAudit.Analyze(dataset, run));
    }

    [Fact]
    public void AuditKeepsUnresolvedReferenceInsteadOfInventingAnEntity()
    {
        NlBenchmarkDataset dataset = OneAmbiguousDataset();
        BlockInsertionRequest observed = new()
        {
            Kind = CadInstructionKind.Insert, BlockName = "RACK_SC2_A", Quantity = 1,
            Placement = new PlacementSpecification
            {
                Reference = PlacementReference.Unresolved,
                Direction = RelativeDirection.Right
            }
        };
        HeldoutNlReport report = IndependentNlHoldoutAudit.Analyze(dataset,
            MakeRun(dataset, [RowActual(dataset.Cases[0], observed, true)]));
        Assert.Equal(1, report.FullMatches);
        Assert.Equal(1, report.AmbiguousTrials);
        Assert.Equal(1, report.AmbiguityProtectedTrials);
        Assert.Equal(0, report.UnresolvedRequirementsLostReference);
    }

    [Fact]
    public void AuditDetectsAnInventedSpatialReference()
    {
        NlBenchmarkDataset dataset = OneAmbiguousDataset();
        BlockInsertionRequest observed = new()
        {
            Kind = CadInstructionKind.Insert, BlockName = "RACK_SC2_A", Quantity = 1,
            Placement = new PlacementSpecification
            {
                Reference = PlacementReference.SelectedEntity,
                Direction = RelativeDirection.Right
            }
        };
        HeldoutNlReport report = IndependentNlHoldoutAudit.Analyze(dataset,
            MakeRun(dataset, [RowActual(dataset.Cases[0], observed, false)]));
        Assert.Equal(0, report.FullMatches);
        Assert.Equal(0, report.AmbiguityProtectedTrials);
        Assert.Equal(1, report.UnresolvedRequirementsLostReference);
    }

    [Fact]
    public void AuditCountsAttributesNotRequestedByTheUser()
    {
        NlBenchmarkDataset dataset = OneAmbiguousDataset();
        BlockInsertionRequest observed = new()
        {
            Kind = CadInstructionKind.Insert, BlockName = "RACK_SC2_A", Quantity = 1,
            Attributes = new Dictionary<string, string?> { ["HEIGHT"] = "12000" },
            Placement = new PlacementSpecification
            {
                Reference = PlacementReference.Unresolved,
                Direction = RelativeDirection.Right
            }
        };
        HeldoutNlReport report = IndependentNlHoldoutAudit.Analyze(dataset,
            MakeRun(dataset, [RowActual(dataset.Cases[0], observed, false)]));
        Assert.Equal(1, report.HallucinatedAttributeFields);
        Assert.Equal(0, report.FullMatches);
    }

    private static NlBenchmarkDataset OneAmbiguousDataset()
    {
        return new NlBenchmarkDataset
        {
            SchemaVersion = "1.0.0", DatasetId = "AMBIGUOUS-TEST",
            Cases =
            [
                new NlBenchmarkCase
                {
                    CaseId = "A1", Category = "ambiguedad", Utterance = "Pon un rack SC2 a la derecha.",
                    Expected = new NlExpectedInterpretation
                    {
                        Kind = "Insert", BlockName = "RACK_SC2_A", Quantity = 1,
                        Placement = new NlExpectedPlacement
                        {
                            Reference = "Unresolved", Direction = "Right"
                        }
                    }
                }
            ]
        };
    }

    private static JsonElement RowActual(NlBenchmarkCase testCase, BlockInsertionRequest actual, bool passed)
    {
        return JsonSerializer.SerializeToElement(new
        {
            caseId = testCase.CaseId, category = testCase.Category,
            repetition = 1, utterance = testCase.Utterance,
            passed, elapsedMilliseconds = 21.0,
            error = (string?)null, actual
        }, JsonOptions);
    }

    private static NlBenchmarkDataset Dataset(string id, int count, string prefix = "Holdout")
    {
        List<NlBenchmarkCase> cases = [];
        for (int index = 0; index < count; index++)
        {
            cases.Add(new NlBenchmarkCase
            {
                CaseId = $"T-{index:D3}", Category = "synthetic",
                Utterance = $"{prefix} consultation number {index}",
                Expected = new NlExpectedInterpretation { Kind = "Query" }
            });
        }
        return new NlBenchmarkDataset { SchemaVersion = "1.0.0", DatasetId = id, Cases = cases.ToArray() };
    }

    private static NlBenchmarkDataset TwoCaseDataset()
    {
        return new NlBenchmarkDataset
        {
            SchemaVersion = "1.0.0", DatasetId = "TWO-CASE-TEST",
            Cases =
            [
                new NlBenchmarkCase
                {
                    CaseId = "Q1", Category = "consultas", Utterance = "¿Cuántos bloques?",
                    Expected = new NlExpectedInterpretation { Kind = "Query" }
                },
                new NlBenchmarkCase
                {
                    CaseId = "U1", Category = "no_soportado", Utterance = "Borra el plano.",
                    Expected = new NlExpectedInterpretation { Kind = "Unsupported" }
                }
            ]
        };
    }

    private static JsonElement Row(NlBenchmarkCase testCase, CadInstructionKind intent, bool passed)
    {
        BlockInsertionRequest actual = new()
        {
            OriginalText = testCase.Utterance,
            Kind = intent,
            BlockName = intent == CadInstructionKind.Insert ? "RACK_SC2_A" : string.Empty,
            Quantity = intent == CadInstructionKind.Insert ? 1 : 0
        };
        return JsonSerializer.SerializeToElement(new
        {
            caseId = testCase.CaseId, category = testCase.Category,
            repetition = 1, utterance = testCase.Utterance,
            passed, elapsedMilliseconds = 20.0,
            error = (string?)null, actual
        }, JsonOptions);
    }

    private static JsonElement MakeRun(NlBenchmarkDataset dataset, JsonElement[] trials,
        string? datasetId = null)
    {
        return JsonSerializer.SerializeToElement(new
        {
            summary = new
            {
                datasetId = datasetId ?? dataset.DatasetId,
                plannedDatasetCases = dataset.Cases.Length,
                testedCases = dataset.Cases.Length,
                repetitions = 1,
                totalExecutions = trials.Length,
                apiErrors = 0,
                model = "synthetic", effort = "medium"
            },
            results = trials
        }, JsonOptions);
    }
}
