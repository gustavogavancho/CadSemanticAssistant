param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Freeze', 'Live', 'Report')]
    [string]$Mode,
    [string]$Model = $env:CSA_OPENAI_MODEL,
    [ValidateSet('low', 'medium', 'high')]
    [string]$Effort = 'medium',
    [ValidateRange(1, 5)]
    [int]$Repeats = 1,
    [ValidateRange(0, 48)]
    [int]$Limit = 0
)
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Holdout = Join-Path $Root 'CadSemanticAssistant.NlHoldoutAudit\TestData\holdout_nl.v1.json'
$Baseline = Join-Path $Root 'CadSemanticAssistant.NlBenchmarks\TestData\benchmark_nl.v1.json'
$Catalog = Join-Path $Root 'CadSemanticAssistant.Plugin\Configuration\catalogo_bloques.v1.json'
$AuditProject = Join-Path $Root 'CadSemanticAssistant.NlHoldoutAudit\CadSemanticAssistant.NlHoldoutAudit.csproj'
$LiveProject = Join-Path $Root 'CadSemanticAssistant.NlBenchmarks\CadSemanticAssistant.NlBenchmarks.csproj'
$Output = Join-Path $Root 'CadSemanticAssistant.NlHoldoutAudit\out\v17-a2'
$FreezeDir = Join-Path $Output 'freeze'
$RawDir = Join-Path $Output 'raw'
$ReportDir = Join-Path $Output 'report'
$Lock = Join-Path $FreezeDir 'holdout_lock.json'
$RawResults = Join-Path $RawDir 'nl_interpretation_results.json'

switch ($Mode) {
    'Freeze' {
        if (Test-Path $Lock) { throw 'El holdout ya está congelado. No sobrescribas el lock.' }
        dotnet run --project $AuditProject -- --mode freeze --dataset $Holdout --baseline $Baseline --out $FreezeDir
    }
    'Live' {
        if (-not (Test-Path $Lock)) { throw 'Ejecuta -Mode Freeze y revisa las etiquetas antes del primer Live.' }
        if ([string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)) { throw 'Falta OPENAI_API_KEY.' }
        if ([string]::IsNullOrWhiteSpace($Model)) { throw 'Falta -Model o CSA_OPENAI_MODEL.' }
        if ($Limit -gt 0) {
            Write-Warning 'La ejecución con -Limit sirve para smoke test; NO se acepta en el informe completo.'
        }
        dotnet run --project $LiveProject -- --mode live --dataset $Holdout --catalog $Catalog --out $RawDir --model $Model --effort $Effort --repeats $Repeats --limit $Limit
    }
    'Report' {
        if (-not (Test-Path $Lock)) { throw 'No existe la congelación SHA-256.' }
        if (-not (Test-Path $RawResults)) { throw 'No existe el archivo bruto de ejecución NL.' }
        dotnet run --project $AuditProject -- --mode report --dataset $Holdout --baseline $Baseline --lock $Lock --results $RawResults --out $ReportDir
    }
}
if ($LASTEXITCODE -ne 0) { throw "Etapa $Mode falló con código $LASTEXITCODE" }
