[CmdletBinding()]
param(
    [ValidateSet('validate', 'run')]
    [string] $Mode = 'run',

    [ValidateRange(1, 100)]
    [int] $Repeats = 3,

    [string] $Out = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'CadSemanticAssistant.GeometryBenchmarks/CadSemanticAssistant.GeometryBenchmarks.csproj'
$dataset = Join-Path $root 'CadSemanticAssistant.GeometryBenchmarks/TestData/benchmark_geom.v1.json'
$catalog = Join-Path $root 'CadSemanticAssistant.Plugin/Configuration/catalogo_bloques.v1.json'
if ([string]::IsNullOrWhiteSpace($Out)) {
    $Out = Join-Path $root 'benchmark-results/geometry-v1.4-a3'
}

foreach ($path in @($project, $dataset, $catalog)) {
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) {
        throw "Missing required file: $path"
    }
}

& dotnet run --project $project -- --mode $Mode --dataset $dataset --catalog $catalog --out $Out --repeats $Repeats
if ($LASTEXITCODE -ne 0) {
    throw "Geometry benchmark failed (exit code $LASTEXITCODE)."
}
