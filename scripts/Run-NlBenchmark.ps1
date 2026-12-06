param(
    [ValidateSet("validate", "live")][string]$Mode = "validate",
    [int]$Repeats = 1,
    [int]$Limit = 0,
    [int]$DelayMs = 200,
    [string]$Model = "",
    [string]$Effort = "",
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $root "benchmark-results"
}
New-Item -Path $OutputDirectory -ItemType Directory -Force | Out-Null
$project = Join-Path $root "CadSemanticAssistant.NlBenchmarks/CadSemanticAssistant.NlBenchmarks.csproj"
$dataset = Join-Path $root "CadSemanticAssistant.NlBenchmarks/TestData/benchmark_nl.v1.json"
$catalog = Join-Path $root "CadSemanticAssistant.Plugin/Configuration/catalogo_bloques.v1.json"
$log = Join-Path $OutputDirectory "nl_benchmark_run.log"

if (-not (Test-Path $project)) { throw "Benchmark project not found: $project" }
if (-not (Test-Path $dataset)) { throw "NL benchmark dataset not found: $dataset" }
if (-not (Test-Path $catalog)) { throw "Catalog not found: $catalog" }
if ($Mode -eq "live" -and [string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)) {
    throw "OPENAI_API_KEY must be set for -Mode live. Never store API keys in the repository."
}

$arguments = @("run", "--project", $project, "--", "--mode", $Mode,
    "--dataset", $dataset, "--catalog", $catalog, "--out", $OutputDirectory,
    "--repeats", "$Repeats", "--limit", "$Limit", "--delay-ms", "$DelayMs")
if (-not [string]::IsNullOrWhiteSpace($Model)) { $arguments += @("--model", $Model) }
if (-not [string]::IsNullOrWhiteSpace($Effort)) { $arguments += @("--effort", $Effort) }

"Started $(Get-Date -Format o); Mode=$Mode; Repeats=$Repeats; Limit=$Limit" |
    Set-Content -Path $log -Encoding UTF8
try {
    & dotnet @arguments 2>&1 | Tee-Object -FilePath $log -Append
    $exitCode = $LASTEXITCODE
    if ($exitCode -ne 0) {
        Write-Host "Benchmark exit code: $exitCode. Inspect $log" -ForegroundColor Yellow
    }
    exit $exitCode
} catch {
    "EXECUTION ERROR: $_" | Tee-Object -FilePath $log -Append
    exit 2
}
