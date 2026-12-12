param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('Freeze', 'Live', 'Report')]
    [string]$Mode,
    [string]$Model = $env:CSA_OPENAI_MODEL,
    [ValidateSet('low', 'medium', 'high')]
    [string]$Effort = 'medium',
    [ValidateRange(1, 5)]
    [int]$Repeats = 1,
    [ValidatePattern('^[a-zA-Z0-9][a-zA-Z0-9_-]{0,40}$')]
    [string]$RunId = 'primary-medium'
)

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$Dataset = Join-Path $Root 'CadSemanticAssistant.NlHoldoutAudit\TestData\regresion_nl_canonica.v1.json'
$Baseline = Join-Path $Root 'CadSemanticAssistant.NlBenchmarks\TestData\benchmark_nl.v1.json'
$PreviousHoldout = Join-Path $Root 'CadSemanticAssistant.NlHoldoutAudit\TestData\holdout_nl.v1.json'
$Catalog = Join-Path $Root 'CadSemanticAssistant.Plugin\Configuration\catalogo_bloques.v1.json'
$Interpreter = Join-Path $Root 'CadSemanticAssistant.Infrastructure.AI.OpenAI\NaturalLanguage\OpenAiBlockInsertionIntentInterpreter.cs'
$Normalizer = Join-Path $Root 'CadSemanticAssistant.Infrastructure.AI.OpenAI\NaturalLanguage\CatalogAttributeValueCanonicalizer.cs'
$AuditorProject = Join-Path $Root 'CadSemanticAssistant.NlHoldoutAudit\CadSemanticAssistant.NlHoldoutAudit.csproj'
$LiveProject = Join-Path $Root 'CadSemanticAssistant.NlBenchmarks\CadSemanticAssistant.NlBenchmarks.csproj'
$Output = Join-Path $Root 'CadSemanticAssistant.NlHoldoutAudit\out\v17-a2c'
$FreezeDir = Join-Path $Output 'freeze'
$RawDir = Join-Path (Join-Path $Output 'raw') $RunId
$ReportDir = Join-Path (Join-Path $Output 'report') $RunId
$Lock = Join-Path $FreezeDir 'holdout_lock.json'
$RawResults = Join-Path $RawDir 'nl_interpretation_results.json'
$RunManifest = Join-Path $RawDir 'run_provenance.json'
$Summary = Join-Path $ReportDir 'holdout_evaluation_summary.json'

function Assert-Exists([string]$Path) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        throw "Archivo requerido no encontrado: $Path"
    }
}
function Normalize-Utterance([string]$InputText) {
    $decomposed = $InputText.Normalize([System.Text.NormalizationForm]::FormD)
    $withoutAccents = [regex]::Replace($decomposed, '\p{Mn}', '')
    $lowercase = $withoutAccents.ToLowerInvariant()
    return [regex]::Replace($lowercase, '[^\p{L}\p{N}]+', ' ').Trim()
}
function Assert-ContentIntegrity {
    Assert-Exists $Dataset
    Assert-Exists $Baseline
    Assert-Exists $PreviousHoldout
    Assert-Exists $Catalog
    Assert-Exists $AuditorProject
    Assert-Exists $LiveProject
    $datasetObject = Get-Content -LiteralPath $Dataset -Raw -Encoding UTF8 | ConvertFrom-Json
    $baselineObject = Get-Content -LiteralPath $Baseline -Raw -Encoding UTF8 | ConvertFrom-Json
    $previousObject = Get-Content -LiteralPath $PreviousHoldout -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($datasetObject.datasetId -ne 'CSA-NL-REG-v1.7-A2C' -or $datasetObject.cases.Count -ne 36) {
        throw 'Dataset A2C incorrecto: se esperan 36 casos e identificador CSA-NL-REG-v1.7-A2C.'
    }
    if (($datasetObject.cases | Select-Object -ExpandProperty category -Unique).Count -ne 7) {
        throw 'Se esperan exactamente 7 categorias en la regresion.'
    }
    $priorPhrases = @{}
    foreach ($item in @($baselineObject.cases) + @($previousObject.cases)) {
        $priorPhrases[(Normalize-Utterance ([string]$item.utterance))] = $true
    }
    $seen = @{}
    foreach ($item in $datasetObject.cases) {
        $normalized = Normalize-Utterance ([string]$item.utterance)
        if ($seen.ContainsKey($normalized)) {
            throw "Instruccion A2C duplicada: $($item.caseId)"
        }
        if ($priorPhrases.ContainsKey($normalized)) {
            throw "Solapamiento textual A2C con v1.3 o v1.7/A2: $($item.caseId)"
        }
        $seen[$normalized] = $true
    }
    Write-Host ('DATASET: A2C; cases=' + $datasetObject.cases.Count + '; categories=7; normalized overlaps=0 (v1.3 + v1.7/A2).')
}
function Assert-Frozen {
    Assert-Exists $Lock
    $stored = Get-Content -LiteralPath $Lock -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($stored.datasetId -ne 'CSA-NL-REG-v1.7-A2C' -or $stored.caseCount -ne 36) {
        throw 'El lock no corresponde a A2C.'
    }
    $currentDatasetHash = (Get-FileHash -LiteralPath $Dataset -Algorithm SHA256).Hash
    $currentBaselineHash = (Get-FileHash -LiteralPath $Baseline -Algorithm SHA256).Hash
    if (-not [string]::Equals($stored.datasetSha256, $currentDatasetHash, [System.StringComparison]::OrdinalIgnoreCase) -or
        -not [string]::Equals($stored.baselineSha256, $currentBaselineHash, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw 'Dataset o baseline cambiados desde Freeze: no ejecutar Live ni Report.'
    }
}
function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet devolvio codigo de error $LASTEXITCODE durante $Mode."
    }
}

Assert-ContentIntegrity
switch ($Mode) {
    'Freeze' {
        if (Test-Path -LiteralPath $Lock) {
            throw 'El conjunto A2C ya esta congelado. No sobrescribas el holdout_lock.json.'
        }
        if (-not (Test-Path -LiteralPath $FreezeDir)) {
            New-Item -ItemType Directory -Path $FreezeDir -Force | Out-Null
        }
        Invoke-Dotnet -Arguments @('run', '--project', $AuditorProject, '--', '--mode', 'freeze',
            '--dataset', $Dataset, '--baseline', $Baseline, '--out', $FreezeDir)
        Write-Host 'LOCKED: revisar y conservar el lock y el dataset. No editar tras este punto.'
    }
    'Live' {
        Assert-Frozen
        Assert-Exists $Interpreter
        Assert-Exists $Normalizer
        if (-not (Get-Content -LiteralPath $Interpreter -Raw).Contains(
            'CatalogAttributeValueCanonicalizer.Normalize(request, catalog).Request')) {
            throw 'No se detecta la integracion A2B. Ejecuta Apply-NlCanonicalizationPatch.ps1.'
        }
        if ([string]::IsNullOrWhiteSpace($env:OPENAI_API_KEY)) {
            throw 'Falta OPENAI_API_KEY: configúrala solo en tu equipo (nunca pegues la clave).'
        }
        if ([string]::IsNullOrWhiteSpace($Model)) {
            throw 'Falta -Model o CSA_OPENAI_MODEL.'
        }
        if ((Test-Path -LiteralPath $RawResults) -or (Test-Path -LiteralPath $RunManifest)) {
            throw "Ya hay evidencias para RunId '$RunId'. Usa otro -RunId; no sobrescribas una corrida anterior."
        }
        if (-not (Test-Path -LiteralPath $RawDir)) {
            New-Item -ItemType Directory -Path $RawDir -Force | Out-Null
        }
        Write-Host "LIVE: RunId=$RunId, model=$Model, effort=$Effort, repeats=$Repeats, cases=36."
        Write-Host 'Las llamadas API pueden tener coste. No se toca ningun DWG ni el holdout anterior.'
        Invoke-Dotnet -Arguments @('run', '--project', $LiveProject, '--', '--mode', 'live',
            '--dataset', $Dataset, '--catalog', $Catalog, '--out', $RawDir,
            '--model', $Model, '--effort', $Effort, '--repeats', $Repeats, '--limit', '0')
        Assert-Exists $RawResults
        $provenance = [ordered]@{
            datasetId = 'CSA-NL-REG-v1.7-A2C'
            runId = $RunId
            model = $Model
            reasoningEffort = $Effort
            repeats = $Repeats
            datasetSha256 = (Get-FileHash -LiteralPath $Dataset -Algorithm SHA256).Hash.ToLowerInvariant()
            catalogSha256 = (Get-FileHash -LiteralPath $Catalog -Algorithm SHA256).Hash.ToLowerInvariant()
            interpreterSha256 = (Get-FileHash -LiteralPath $Interpreter -Algorithm SHA256).Hash.ToLowerInvariant()
            canonicalizerSha256 = (Get-FileHash -LiteralPath $Normalizer -Algorithm SHA256).Hash.ToLowerInvariant()
            rawResultsSha256 = (Get-FileHash -LiteralPath $RawResults -Algorithm SHA256).Hash.ToLowerInvariant()
            dateUtc = [DateTimeOffset]::UtcNow.ToString('o')
        }
        [System.IO.File]::WriteAllText($RunManifest,
            ($provenance | ConvertTo-Json -Depth 4), ([System.Text.UTF8Encoding]::new($false)))
        Write-Host "RAW SAVED: $RawDir"
    }
    'Report' {
        Assert-Frozen
        Assert-Exists $RawResults
        Assert-Exists $RunManifest
        $provenance = Get-Content -LiteralPath $RunManifest -Raw -Encoding UTF8 | ConvertFrom-Json
        $rawHash = (Get-FileHash -LiteralPath $RawResults -Algorithm SHA256).Hash
        if (-not [string]::Equals($provenance.rawResultsSha256, $rawHash, [System.StringComparison]::OrdinalIgnoreCase)) {
            throw 'El resultado bruto fue modificado desde Live. La auditoria se detuvo.'
        }
        if (Test-Path -LiteralPath $Summary) {
            throw 'Este informe ya existe; no sobrescribir una auditoria previa.'
        }
        if (-not (Test-Path -LiteralPath $ReportDir)) {
            New-Item -ItemType Directory -Path $ReportDir -Force | Out-Null
        }
        Invoke-Dotnet -Arguments @('run', '--project', $AuditorProject, '--', '--mode', 'report',
            '--dataset', $Dataset, '--baseline', $Baseline,
            '--lock', $Lock, '--results', $RawResults, '--out', $ReportDir)
        Write-Host "AUDIT SAVED: $ReportDir"
    }
}
