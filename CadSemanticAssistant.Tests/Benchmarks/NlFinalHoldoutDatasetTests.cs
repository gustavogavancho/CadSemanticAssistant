using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CadSemanticAssistant.Application.Benchmarks;

namespace CadSemanticAssistant.Tests.Benchmarks;

public sealed class NlFinalHoldoutDatasetTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void CandidateDatasetHasExpectedDistributionAndNoHistoricalTextOverlap()
    {
        NlBenchmarkDataset dataset = Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "holdout_nl.final.v1.json");
        Assert.Equal("CSA-NL-HO-v1.7-A2F", dataset.DatasetId);
        Assert.Equal(48, dataset.Cases.Length);
        Assert.Equal(Enumerable.Range(1, 48).Select(i => $"FE-{i:000}"), dataset.Cases.Select(c => c.CaseId));
        Assert.Equal(6, dataset.Cases.Select(c => c.Category).Distinct().Count());
        Assert.Equal(12, dataset.Cases.Count(c => c.Category == "equivalencias"));
        foreach (string category in new[] { "combinaciones", "negacion_contradiccion", "temporal_no_soportada", "espacial_semantica" })
        {
            Assert.Equal(8, dataset.Cases.Count(c => c.Category == category));
        }
        Assert.Equal(4, dataset.Cases.Count(c => c.Category == "no_soportada"));
        Assert.All(dataset.Cases, c => Assert.False(string.IsNullOrWhiteSpace(c.Utterance)));
        Assert.Empty(IndependentNlHoldoutAudit.ValidateDataset(dataset, Read("CadSemanticAssistant.NlBenchmarks", "TestData", "benchmark_nl.v1.json")));
        Assert.Empty(IndependentNlHoldoutAudit.ValidateDataset(dataset, Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "holdout_nl.v1.json")));
        Assert.Empty(IndependentNlHoldoutAudit.ValidateDataset(dataset, Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "regresion_nl_canonica.v1.json")));
        Assert.Empty(IndependentNlHoldoutAudit.ValidateDataset(dataset, Read("CadSemanticAssistant.NlHoldoutAudit", "TestData", "holdout_nl.post_a2d.v1.json")));
        Assert.All(dataset.Cases.Where(c => c.Category == "temporal_no_soportada"), c =>
        {
            Assert.NotNull(c.Expected.Placement);
            Assert.Equal(1, c.Expected.Placement!.MinUnsupportedRequirements);
            Assert.True(c.Expected.Attributes.ContainsKey("MODE"));
        });
        foreach (NlBenchmarkCase item in dataset.Cases)
        {
            if (item.Expected.Attributes.TryGetValue("MODE", out string? mode))
            {
                Assert.Contains(mode, new[] { "Steady", "Flash" });
            }
            if (item.Expected.Attributes.TryGetValue("COLOR", out string? color))
            {
                Assert.Contains(color, new[] { "Red", "Green", "Amber" });
            }
            if (item.Category == "no_soportada")
            {
                Assert.Equal("Unsupported", item.Expected.Kind);
                Assert.Null(item.Expected.Placement);
                Assert.Empty(item.Expected.Attributes);
            }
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
