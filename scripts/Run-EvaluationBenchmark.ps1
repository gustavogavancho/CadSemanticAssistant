param(
    [ValidateSet('validate', 'report')]
    [string]$Mode = 'validate',
    [string]$Observations = '',
    [string]$Out = ''
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $root 'CadSemanticAssistant.EvaluationBenchmarks\CadSemanticAssistant.EvaluationBenchmarks.csproj'
$dataset = Join-Path $root 'CadSemanticAssistant.EvaluationBenchmarks\TestData\evaluacion_cad.v1.json'
$arguments = @('run', '--project', $project, '--', '--mode', $Mode, '--dataset', $dataset)
if ($Mode -eq 'report') {
    if ([string]::IsNullOrWhiteSpace($Observations)) {
        throw 'Provide -Observations <actual-json-file> for report mode.'
    }
    if ([string]::IsNullOrWhiteSpace($Out)) {
        $Out = Join-Path $root 'CadSemanticAssistant.EvaluationBenchmarks\out'
    }
    $arguments += @('--observations', $Observations, '--out', $Out)
}
& dotnet @arguments
exit $LASTEXITCODE
