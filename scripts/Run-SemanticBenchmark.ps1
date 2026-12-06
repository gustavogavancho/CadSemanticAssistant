# CadSemanticAssistant v1.2 - Diagnostic benchmark launcher
# Replace scripts/Run-SemanticBenchmark.ps1 with this file if desired.
param(
    [string]$OutputDirectory = ""
)

$ErrorActionPreference = 'Stop'

try {
    $root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
    if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
        $OutputDirectory = Join-Path $root 'benchmark-results'
    } elseif (-not [System.IO.Path]::IsPathRooted($OutputDirectory)) {
        $OutputDirectory = Join-Path (Get-Location).Path $OutputDirectory
    }
    $OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)

    # Create the output folder BEFORE compilation/loading so diagnostics survive failures.
    New-Item -Path $OutputDirectory -ItemType Directory -Force | Out-Null
    $logPath = Join-Path $OutputDirectory 'benchmark_run.log'
    "CadSemanticAssistant benchmark diagnostic run: $(Get-Date -Format o)" | Set-Content -Path $logPath -Encoding UTF8
    "Solution root: $root" | Add-Content -Path $logPath -Encoding UTF8
    "Output directory: $OutputDirectory" | Add-Content -Path $logPath -Encoding UTF8

    $project = Join-Path $root 'CadSemanticAssistant.Benchmarks/CadSemanticAssistant.Benchmarks.csproj'
    $dataset = Join-Path $root 'CadSemanticAssistant.Benchmarks/TestData/benchmark_semantico.v1.json'
    $catalog = Join-Path $root 'CadSemanticAssistant.Plugin/Configuration/catalogo_bloques.v1.json'
    $rules = Join-Path $root 'CadSemanticAssistant.Plugin/Configuration/reglas_dominio.v1.json'

    foreach ($entry in @(
        @{ Name = 'Project'; Path = $project },
        @{ Name = 'Dataset'; Path = $dataset },
        @{ Name = 'Catalog'; Path = $catalog },
        @{ Name = 'Rules'; Path = $rules }
    )) {
        if (-not (Test-Path -LiteralPath $entry.Path -PathType Leaf)) {
            throw "Missing $($entry.Name): $($entry.Path)"
        }
    }

    $dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
    if (-not $dotnet) {
        throw 'The dotnet command was not found. Install the .NET 10 SDK and open a new PowerShell terminal.'
    }

    Write-Host "Solution root: $root"
    Write-Host "Reports directory: $OutputDirectory"
    Write-Host "Diagnostic log: $logPath"

    $arguments = @('run', '--project', $project, '--',
        '--dataset', $dataset,
        '--catalog', $catalog,
        '--rules', $rules,
        '--out', $OutputDirectory)

    # Keep native build/runtime errors in the log. Preserve the process exit code.
    $originalErrorPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $dotnet.Source @arguments 2>&1 | Tee-Object -FilePath $logPath -Append
        $exitCode = $LASTEXITCODE
    } finally {
        $ErrorActionPreference = $originalErrorPreference
    }

    if ($exitCode -ne 0) {
        Write-Host "Benchmark did not complete (exit code $exitCode). Read: $logPath" -ForegroundColor Red
        exit $exitCode
    }

    $csvPath = Join-Path $OutputDirectory 'semantic_benchmark_results.csv'
    $jsonPath = Join-Path $OutputDirectory 'semantic_benchmark_results.json'
    if (-not (Test-Path -LiteralPath $csvPath -PathType Leaf) -or
        -not (Test-Path -LiteralPath $jsonPath -PathType Leaf)) {
        throw "The benchmark returned success, but one or both report files are missing: $csvPath and $jsonPath"
    }

    Write-Host 'Benchmark completed. Both CSV and JSON reports were generated.' -ForegroundColor Green
    Write-Host "CSV: $csvPath"
    Write-Host "JSON: $jsonPath"
    exit 0
}
catch {
    $message = "ERROR: $($_.Exception.Message)"
    Write-Host $message -ForegroundColor Red
    if ($logPath -and (Test-Path -LiteralPath (Split-Path -Parent $logPath))) {
        $message | Add-Content -Path $logPath -Encoding UTF8
        Write-Host "Diagnostic log: $logPath"
    }
    exit 2
}
