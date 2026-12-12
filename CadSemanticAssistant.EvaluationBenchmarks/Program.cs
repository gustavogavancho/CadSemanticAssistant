using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadSemanticAssistant.Application.Evaluation;

namespace CadSemanticAssistant.EvaluationBenchmarks;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            Dictionary<string, string> flags = Parse(args);
            string mode = Required(flags, "--mode");
            if (mode is not ("validate" or "report"))
            {
                throw new ArgumentException("--mode must be validate or report.");
            }
            string datasetPath = Required(flags, "--dataset");
            if (!File.Exists(datasetPath))
            {
                throw new FileNotFoundException("Dataset does not exist.", datasetPath);
            }
            JsonSerializerOptions json = new(JsonSerializerDefaults.Web)
            {
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                WriteIndented = true
            };
            json.Converters.Add(new JsonStringEnumConverter());
            CadEvaluationDataset dataset = JsonSerializer.Deserialize<CadEvaluationDataset>(
                File.ReadAllText(datasetPath), json) ?? throw new InvalidDataException("Invalid dataset JSON.");
            CadEvaluationAnalyzer.ValidateDataset(dataset);
            Console.WriteLine($"Valid dataset: {dataset.DatasetId}; tasks={dataset.Tasks.Length}; " +
                $"technical={dataset.Tasks.Count(item => item.Kind == "Technical")}; " +
                $"usability={dataset.Tasks.Count(item => item.Kind == "Usability")}.");
            if (mode == "validate")
            {
                Console.WriteLine("Validation only. No fabricated observations or AutoCAD actions.");
                return 0;
            }
            string observationsPath = Required(flags, "--observations");
            string output = Required(flags, "--out");
            if (!File.Exists(observationsPath))
            {
                throw new FileNotFoundException("Observations do not exist.", observationsPath);
            }
            CadEvaluationObservation[] observations = JsonSerializer.Deserialize<CadEvaluationObservation[]>(
                File.ReadAllText(observationsPath), json) ?? throw new InvalidDataException("Invalid observations JSON.");
            CadEvaluationReport report = CadEvaluationAnalyzer.Analyze(dataset, observations);
            Directory.CreateDirectory(output);
            string jsonPath = Path.Combine(output, "evaluation_summary.json");
            File.WriteAllText(jsonPath, JsonSerializer.Serialize(new
            {
                schemaVersion = "1.0.0",
                producedAtUtc = DateTimeOffset.UtcNow,
                report,
                provenance = new
                {
                    datasetSha256 = Hash(datasetPath),
                    observationsSha256 = Hash(observationsPath),
                    runtime = RuntimeInformation.FrameworkDescription,
                    os = RuntimeInformation.OSDescription
                },
                limitations = "Only supplied, researcher-verified observations are analyzed. " +
                    "Missing tasks are not treated as failures or successes. " +
                    "Metrics are descriptive; no p-values, causal inference or representativeness claim. " +
                    "Timing excludes no undocumented work; observer must define timing boundaries. " +
                    "A boolean verification requires independent DWG inspection. " +
                    "Technical safety probes are not human usability trials."
            }, json), new UTF8Encoding(false));
            string csvPath = Path.Combine(output, "evaluation_trials.csv");
            StringBuilder csv = new();
            csv.AppendLine("trialId;taskId;participantId;condition;expectedOutcome;observedOutcome;outcomeMatch;deltaMatch;safetyChecksPass;codeMatch;success;elapsedSeconds;easeScore1To7");
            foreach (CadEvaluationTrialResult trial in report.Trials)
            {
                csv.AppendLine(string.Join(';', new[]
                {
                    trial.TrialId,
                    trial.TaskId,
                    trial.ParticipantId,
                    trial.Condition.ToString(),
                    trial.ExpectedOutcome.ToString(),
                    trial.ObservedOutcome.ToString(),
                    trial.OutcomeMatch.ToString(),
                    trial.DeltaMatch.ToString(),
                    trial.SafetyChecksPass.ToString(),
                    trial.CodeMatch.ToString(),
                    trial.Success.ToString(),
                    trial.ElapsedSeconds?.ToString("F3", CultureInfo.InvariantCulture) ?? string.Empty,
                    trial.EaseScore1To7?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
                }));
            }
            File.WriteAllText(csvPath, csv.ToString(), new UTF8Encoding(false));
            Console.WriteLine($"Observed trials: {report.ObservedTrials}; successful: {report.SuccessfulTrials}; " +
                $"observed task IDs: {report.DistinctObservedTasks}/{report.DefinedTasks}; " +
                $"missing task IDs: {report.UnobservedTaskIds.Length}.");
            if (report.ObservedTrials == 0)
            {
                Console.WriteLine("NO MEASURED DATA: observed success rate is null, not 0% or 100%.");
            }
            Console.WriteLine($"Human participants: {report.ParticipantCount}; " +
                $"paired comparisons: {report.CompleteUsabilityPairs}.");
            Console.WriteLine($"Saved: {jsonPath}; {csvPath}");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception.Message);
            Console.Error.WriteLine("Usage: --mode validate|report --dataset <path> " +
                "[--observations <path> --out <directory>]");
            return 2;
        }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        if (args.Length % 2 != 0)
        {
            throw new ArgumentException("Every flag needs a value.");
        }
        Dictionary<string, string> result = new(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index += 2)
        {
            if (args[index] is not ("--mode" or "--dataset" or "--observations" or "--out") ||
                !result.TryAdd(args[index], args[index + 1]))
            {
                throw new ArgumentException($"Invalid or duplicate flag: {args[index]}.");
            }
        }
        return result;
    }

    private static string Required(IReadOnlyDictionary<string, string> flags, string key) =>
        flags.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value : throw new ArgumentException($"Missing required flag: {key}.");

    private static string Hash(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }
}
