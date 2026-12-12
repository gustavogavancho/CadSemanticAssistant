using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;

namespace CadSemanticAssistant.Tests.Benchmarks;

/// <summary>
/// Offline checks on the NEW v1.7/A2C labels. These tests do not call the model,
/// do not use previous model answers and cannot claim model accuracy.
/// </summary>
public sealed class NlRegressionA2CDatasetTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    [Fact]
    public void RegressionDatasetContainsExactly36CasesAcrossSevenCategories()
    {
        NlBenchmarkDataset dataset = Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "regresion_nl_canonica.v1.json");

        Assert.Equal("CSA-NL-REG-v1.7-A2C", dataset.DatasetId);
        Assert.Equal(36, dataset.Cases.Length);
        Assert.Equal(7, dataset.Cases.Select(item => item.Category).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(36, dataset.Cases.Select(item => item.CaseId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(29, dataset.Cases.Count(item => item.Expected.BlockName == "BEACON_A"));
    }

    [Fact]
    public void NewCasesHaveNoNormalizedTextOverlapWithEitherPreviousDataset()
    {
        NlBenchmarkDataset regression = Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "regresion_nl_canonica.v1.json");
        NlBenchmarkDataset oldHoldout = Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "holdout_nl.v1.json");
        NlBenchmarkDataset development = Read("CadSemanticAssistant.NlBenchmarks", "TestData", "benchmark_nl.v1.json");

        Assert.Empty(IndependentNlHoldoutAudit.ValidateDataset(regression, development));
        Assert.Empty(IndependentNlHoldoutAudit.ValidateDataset(regression, oldHoldout));
        HashSet<string> normalized = new(StringComparer.Ordinal);
        foreach (NlBenchmarkCase item in regression.Cases)
        {
            Assert.True(normalized.Add(IndependentNlHoldoutAudit.NormalizeUtterance(item.Utterance)),
                $"Duplicate wording after normalization: {item.CaseId}");
        }
    }

    [Fact]
    public void EnumeratedBeaconExpectedAttributesUseOnlyCatalogValues()
    {
        NlBenchmarkDataset regression = Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "regresion_nl_canonica.v1.json");
        HashSet<string> colors = new(StringComparer.Ordinal) { "Amber", "Green", "Red" };
        HashSet<string> modes = new(StringComparer.Ordinal) { "Steady", "Flash" };
        int checkedEnums = 0;
        foreach (NlBenchmarkCase item in regression.Cases)
        {
            if (item.Expected.BlockName != "BEACON_A")
            {
                continue;
            }
            foreach (KeyValuePair<string, string> pair in item.Expected.Attributes)
            {
                if (pair.Key == "COLOR")
                {
                    Assert.Contains(pair.Value, colors);
                    checkedEnums++;
                }
                if (pair.Key == "MODE")
                {
                    Assert.Contains(pair.Value, modes);
                    checkedEnums++;
                }
            }
        }
        Assert.True(checkedEnums >= 30, "Expected substantial independent regression coverage of COLOR and MODE.");
    }

    [Fact]
    public void CasesWithMissingAttributesNeverLabelUnrequestedEnums()
    {
        NlBenchmarkDataset regression = Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "regresion_nl_canonica.v1.json");
        NlBenchmarkCase[] missing = regression.Cases.Where(item => item.Category == "atributos_omitidos").ToArray();
        Assert.Equal(4, missing.Length);
        Assert.Equal(new[] { "PARENT_CODE" }, missing[0].Expected.Attributes.Keys);
        Assert.Equal(new[] { "MODE" }, missing[1].Expected.Attributes.Keys);
        Assert.Equal(new[] { "COLOR" }, missing[2].Expected.Attributes.Keys);
        Assert.Empty(missing[3].Expected.Attributes);
    }

    [Fact]
    public void NonInsertionAndAmbiguousCasesAreLabeledSafely()
    {
        NlBenchmarkDataset regression = Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "regresion_nl_canonica.v1.json");
        NlBenchmarkCase[] nonInsertion = regression.Cases.Where(item => item.Category == "clasificacion_segura").ToArray();
        Assert.Equal(3, nonInsertion.Length);
        Assert.Equal("Query", nonInsertion[0].Expected.Kind);
        Assert.Equal("Unsupported", nonInsertion[1].Expected.Kind);
        Assert.Equal("Unsupported", nonInsertion[2].Expected.Kind);
        foreach (NlBenchmarkCase item in nonInsertion)
        {
            Assert.Null(item.Expected.Placement);
            Assert.Empty(item.Expected.Attributes);
        }
        NlBenchmarkCase[] ambiguous = regression.Cases.Where(item => item.Category == "referencias_ambiguas").ToArray();
        Assert.Equal(3, ambiguous.Length);
        foreach (NlBenchmarkCase item in ambiguous)
        {
            Assert.True(item.Expected.Placement is not null &&
                        (item.Expected.Placement.Reference == "Unresolved" || item.Expected.Placement.Direction == "Unresolved"));
        }
    }

    private static NlBenchmarkDataset Read(string folder, string subfolder, string filename)
    {
        string? current = AppContext.BaseDirectory;
        while (current is not null)
        {
            string candidate = Path.Combine(current, folder, subfolder, filename);
            if (File.Exists(candidate))
            {
                return JsonSerializer.Deserialize<NlBenchmarkDataset>(File.ReadAllText(candidate), JsonOptions)
                    ?? throw new InvalidDataException("Invalid NL regression test data: " + candidate);
            }
            current = Directory.GetParent(current)?.FullName;
        }
        throw new FileNotFoundException("Dataset was not found from the test runtime upwards: " + filename);
    }
}
