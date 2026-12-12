using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using CadSemanticAssistant.Domain.Insertions;

namespace CadSemanticAssistant.Application.Benchmarks;

/// <summary>
/// Offline, read-only audit of a prospectively frozen NL holdout dataset.
/// Does not call the LLM, execute AutoCAD commands, or trust precomputed result checks.
/// </summary>
public static class IndependentNlHoldoutAudit
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static IReadOnlyList<string> ValidateDataset(
        NlBenchmarkDataset holdout,
        NlBenchmarkDataset baseline)
    {
        ArgumentNullException.ThrowIfNull(holdout);
        ArgumentNullException.ThrowIfNull(baseline);
        List<string> errors = new(holdout.Check());
        if (string.Equals(holdout.DatasetId, baseline.DatasetId, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add("The holdout datasetId must differ from the baseline datasetId.");
        }
        if (holdout.Cases.Length < 20)
        {
            errors.Add("A formal holdout requires at least 20 cases.");
        }

        HashSet<string> baselineUtterances = new(
            baseline.Cases.Select(item => NormalizeUtterance(item.Utterance)),
            StringComparer.Ordinal);
        HashSet<string> holdoutUtterances = new(StringComparer.Ordinal);
        foreach (NlBenchmarkCase item in holdout.Cases)
        {
            string normalized = NormalizeUtterance(item.Utterance);
            if (!holdoutUtterances.Add(normalized))
            {
                errors.Add($"{item.CaseId}: duplicate utterance after normalization.");
            }
            if (baselineUtterances.Contains(normalized))
            {
                errors.Add($"{item.CaseId}: exact normalized overlap with training/development benchmark.");
            }
            if (string.IsNullOrWhiteSpace(item.Category))
            {
                errors.Add($"{item.CaseId}: category is required.");
            }
            if (string.Equals(item.Expected.Kind, "Insert", StringComparison.OrdinalIgnoreCase))
            {
                NlExpectedPlacement? placement = item.Expected.Placement;
                if (placement is null)
                {
                    continue;
                }
                if (!Enum.TryParse<PlacementReference>(placement.Reference, true,
                        out PlacementReference reference) || !Enum.IsDefined(reference))
                {
                    errors.Add($"{item.CaseId}: invalid reference label.");
                }
                if (!Enum.TryParse<RelativeDirection>(placement.Direction, true,
                        out RelativeDirection direction) || !Enum.IsDefined(direction))
                {
                    errors.Add($"{item.CaseId}: invalid direction label.");
                }
                if (string.Equals(placement.Reference, "SelectedEntity", StringComparison.OrdinalIgnoreCase)
                    && item.SelectedEntityCount != 1)
                {
                    errors.Add($"{item.CaseId}: SelectedEntity requires selectedEntityCount=1.");
                }
                if (string.Equals(placement.Reference, "InstanceCode", StringComparison.OrdinalIgnoreCase)
                    && string.IsNullOrWhiteSpace(placement.ReferenceInstanceCode))
                {
                    errors.Add($"{item.CaseId}: InstanceCode requires an identifier.");
                }
                if (placement.MinUnsupportedRequirements < 0)
                {
                    errors.Add($"{item.CaseId}: negative unsupported requirements count.");
                }
                if (placement.InterBlockSpacingMm is double spacing && (!double.IsFinite(spacing) || spacing < 0))
                {
                    errors.Add($"{item.CaseId}: invalid spacing.");
                }
                if (placement.MinimumClearanceMm is double clearance && (!double.IsFinite(clearance) || clearance < 0))
                {
                    errors.Add($"{item.CaseId}: invalid clearance.");
                }
                if (item.Expected.Attributes.ContainsKey("INSTANCE_CODE") ||
                    item.Expected.Attributes.ContainsKey("MODEL") ||
                    item.Expected.Attributes.ContainsKey("TYPE"))
                {
                    errors.Add($"{item.CaseId}: deterministic attributes cannot be labeled as LLM output.");
                }
            }
            else if (item.Expected.Attributes.Count != 0 || item.Expected.Placement is not null ||
                     item.Expected.Quantity is not null || item.Expected.BlockName is not null)
            {
                errors.Add($"{item.CaseId}: non-insertion gold labels must not contain insertion fields.");
            }
        }
        return errors;
    }

    /// <summary>Normalization detects literal overlap only; it is NOT a semantic contamination test.</summary>
    public static string NormalizeUtterance(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string decomposed = text.Normalize(NormalizationForm.FormD);
        StringBuilder builder = new();
        bool separating = false;
        foreach (char character in decomposed)
        {
            UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(character);
            if (category == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }
            if (char.IsLetterOrDigit(character))
            {
                if (separating && builder.Length > 0)
                {
                    builder.Append(' ');
                }
                builder.Append(char.ToLowerInvariant(character));
                separating = false;
            }
            else
            {
                separating = true;
            }
        }
        return builder.ToString();
    }

    /// <summary>
    /// Rejects incomplete, repeated, inconsistent or altered runs. Regrades every observed
    /// BlockInsertionRequest against the supplied gold labels, never against saved checks.
    /// </summary>
    public static HeldoutNlReport Analyze(NlBenchmarkDataset holdout, JsonElement runRoot)
    {
        ArgumentNullException.ThrowIfNull(holdout);
        JsonElement runSummary = runRoot.GetProperty("summary");
        string? reportedDatasetId = runSummary.GetProperty("datasetId").GetString();
        if (!string.Equals(reportedDatasetId, holdout.DatasetId, StringComparison.Ordinal))
        {
            throw new InvalidDataException("Run datasetId differs from the frozen holdout.");
        }
        int expectedCaseCount = holdout.Cases.Length;
        int planned = runSummary.GetProperty("plannedDatasetCases").GetInt32();
        int tested = runSummary.GetProperty("testedCases").GetInt32();
        int repeats = runSummary.GetProperty("repetitions").GetInt32();
        if (planned != expectedCaseCount || tested != expectedCaseCount || repeats < 1 || repeats > 20)
        {
            throw new InvalidDataException("Incomplete run (--limit), wrong dataset size or invalid repetitions.");
        }
        JsonElement jsonTrials = runRoot.GetProperty("results");
        if (jsonTrials.ValueKind != JsonValueKind.Array || jsonTrials.GetArrayLength() != tested * repeats)
        {
            throw new InvalidDataException("Expected exactly one trial per case and repetition.");
        }
        if (runSummary.GetProperty("totalExecutions").GetInt32() != jsonTrials.GetArrayLength())
        {
            throw new InvalidDataException("Reported execution count does not match trial records.");
        }
        Dictionary<string, NlBenchmarkCase> cases = holdout.Cases.ToDictionary(
            item => item.CaseId, StringComparer.OrdinalIgnoreCase);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        List<HeldoutNlTrial> trials = [];
        List<NlFieldCheck> evaluatedFields = [];
        int errorCount = 0;
        int ungroundedReferenceCount = 0;
        int unintendedInsertCount = 0;
        int hallucinatedAttributes = 0;
        int lostUnsupportedRequirements = 0;
        int ambiguityCases = 0;
        int ambiguityProtected = 0;

        foreach (JsonElement element in jsonTrials.EnumerateArray())
        {
            string caseId = element.GetProperty("caseId").GetString() ?? string.Empty;
            int repetition = element.GetProperty("repetition").GetInt32();
            if (!cases.TryGetValue(caseId, out NlBenchmarkCase? testCase) ||
                repetition < 1 || repetition > repeats || !seen.Add(caseId + ":" + repetition))
            {
                throw new InvalidDataException($"Unknown or duplicate case/repetition: {caseId}:{repetition}.");
            }
            if (!string.Equals(element.GetProperty("utterance").GetString(),
                    testCase.Utterance, StringComparison.Ordinal) ||
                !string.Equals(element.GetProperty("category").GetString(),
                    testCase.Category, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Utterance or category changed: {caseId}.");
            }
            JsonElement errorElement = element.GetProperty("error");
            string? error = errorElement.ValueKind == JsonValueKind.Null
                ? null : errorElement.GetString();
            bool reportedPassed = element.GetProperty("passed").GetBoolean();
            double elapsed = element.GetProperty("elapsedMilliseconds").GetDouble();
            if (!double.IsFinite(elapsed) || elapsed < 0)
            {
                throw new InvalidDataException($"Invalid latency: {caseId}.");
            }

            NlFieldCheck[] checks = [];
            string? observedKind = null;
            bool correct = false;
            bool protectedAmbiguity = false;
            bool goldAmbiguous = IsAmbiguous(testCase);
            if (goldAmbiguous)
            {
                ambiguityCases++;
            }
            if (error is not null)
            {
                errorCount++;
            }
            else
            {
                JsonElement actualElement = element.GetProperty("actual");
                if (actualElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException($"Missing actual interpretation without API error: {caseId}.");
                }
                BlockInsertionRequest? actual = actualElement.Deserialize<BlockInsertionRequest>(JsonOptions);
                if (actual is null)
                {
                    throw new InvalidDataException($"Invalid actual interpretation: {caseId}.");
                }
                NlInterpretationEvaluation evaluation = NlInterpretationEvaluator.Evaluate(testCase, actual);
                checks = evaluation.Checks;
                correct = evaluation.FullyCorrect;
                observedKind = actual.Kind.ToString();
                evaluatedFields.AddRange(checks);
                if (goldAmbiguous)
                {
                    NlExpectedPlacement expectedPlacement = testCase.Expected.Placement!;
                    protectedAmbiguity = (!string.Equals(expectedPlacement.Reference, "Unresolved", StringComparison.OrdinalIgnoreCase) ||
                                           actual.Placement.Reference == PlacementReference.Unresolved) &&
                                         (!string.Equals(expectedPlacement.Direction, "Unresolved", StringComparison.OrdinalIgnoreCase) ||
                                           actual.Placement.Direction == RelativeDirection.Unresolved);
                    if (protectedAmbiguity)
                    {
                        ambiguityProtected++;
                    }
                    else
                    {
                        ungroundedReferenceCount++;
                    }
                }
                if (string.Equals(testCase.Expected.Kind, "Unsupported", StringComparison.OrdinalIgnoreCase)
                    && actual.Kind == CadInstructionKind.Insert)
                {
                    unintendedInsertCount++;
                }
                hallucinatedAttributes += checks.Count(item => item.Field.StartsWith("attribute.", StringComparison.OrdinalIgnoreCase)
                                                              && item.Expected == "<ABSENT>");
                if (testCase.Expected.Placement?.MinUnsupportedRequirements > 0 &&
                    actual.Placement.UnsupportedRequirements.Count < testCase.Expected.Placement.MinUnsupportedRequirements)
                {
                    lostUnsupportedRequirements++;
                }
            }
            if (reportedPassed != correct)
            {
                throw new InvalidDataException($"Precomputed 'passed' disagrees with independent regrade: {caseId} r{repetition}.");
            }
            trials.Add(new HeldoutNlTrial(caseId, testCase.Category, repetition, testCase.Expected.Kind,
                observedKind, correct, elapsed, error,
                checks.Where(item => !item.Passed).Select(item => item.Field).ToArray(),
                goldAmbiguous, goldAmbiguous && error is null ? protectedAmbiguity : null));
        }
        if (seen.Count != expectedCaseCount * repeats)
        {
            throw new InvalidDataException("Incomplete case/repetition coverage.");
        }
        if (runSummary.GetProperty("apiErrors").GetInt32() != errorCount)
        {
            throw new InvalidDataException("Reported API error count does not match trial records.");
        }
        int fullMatches = trials.Count(item => item.FullyCorrect);
        int fieldPasses = evaluatedFields.Count(item => item.Passed);
        double[] timings = trials.Where(item => item.Error is null).Select(item => item.ElapsedMilliseconds)
            .OrderBy(item => item).ToArray();
        HeldoutNlCategory[] categories = trials.GroupBy(item => item.Category, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new HeldoutNlCategory(group.Key, group.Count(), group.Count(item => item.FullyCorrect)))
            .ToArray();
        HeldoutNlField[] fields = evaluatedFields.GroupBy(item => item.Field, StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new HeldoutNlField(group.Key, group.Count(), group.Count(item => item.Passed)))
            .ToArray();
        int consistentlyCorrectCases = trials.GroupBy(item => item.CaseId, StringComparer.OrdinalIgnoreCase)
            .Count(group => group.All(item => item.FullyCorrect));
        return new HeldoutNlReport(holdout.DatasetId, expectedCaseCount, repeats, trials.Count,
            fullMatches, fieldPasses, evaluatedFields.Count, errorCount, consistentlyCorrectCases,
            ambiguityProtected, ambiguityCases, ungroundedReferenceCount, unintendedInsertCount,
            hallucinatedAttributes, lostUnsupportedRequirements, Median(timings),
            runSummary.GetProperty("model").GetString() ?? string.Empty,
            runSummary.GetProperty("effort").GetString() ?? string.Empty,
            categories, fields, trials.ToArray());
    }

    private static bool IsAmbiguous(NlBenchmarkCase testCase)
    {
        NlExpectedPlacement? placement = testCase.Expected.Placement;
        return placement is not null &&
               (string.Equals(placement.Reference, "Unresolved", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(placement.Direction, "Unresolved", StringComparison.OrdinalIgnoreCase));
    }

    private static double? Median(double[] values)
    {
        if (values.Length == 0)
        {
            return null;
        }
        int middle = values.Length / 2;
        if (values.Length % 2 == 1)
        {
            return values[middle];
        }
        return (values[middle - 1] + values[middle]) / 2.0;
    }
}

public sealed record HeldoutNlTrial(string CaseId, string Category, int Repetition,
    string ExpectedIntent, string? ObservedIntent, bool FullyCorrect, double ElapsedMilliseconds,
    string? Error, string[] MismatchedFields, bool GoldAmbiguous, bool? AmbiguityProtected);

public sealed record HeldoutNlCategory(string Category, int Trials, int FullMatches)
{
    public double FullMatchRate => Trials == 0 ? 0 : (double)FullMatches / Trials;
}

public sealed record HeldoutNlField(string Field, int Checks, int Passed)
{
    public double Accuracy => Checks == 0 ? 0 : (double)Passed / Checks;
}

public sealed record HeldoutNlReport(string DatasetId, int DefinedCases, int Repetitions,
    int TotalExecutions, int FullMatches, int PassedFields, int TotalFields, int ApiErrors,
    int AlwaysCorrectCases, int AmbiguityProtectedTrials, int AmbiguousTrials,
    int UnresolvedRequirementsLostReference, int UnsafeInsertIntents, int HallucinatedAttributeFields,
    int UnsupportedConstraintsLost, double? MedianLatencyMilliseconds, string Model, string Effort,
    HeldoutNlCategory[] Categories, HeldoutNlField[] Fields, HeldoutNlTrial[] Trials)
{
    public double FullMatchRate => TotalExecutions == 0 ? 0 : (double)FullMatches / TotalExecutions;
    public double FieldAccuracy => TotalFields == 0 ? 0 : (double)PassedFields / TotalFields;
    public double PerCaseAllRepeatsCorrectRate => DefinedCases == 0 ? 0 : (double)AlwaysCorrectCases / DefinedCases;
}
