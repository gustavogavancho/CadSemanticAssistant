param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path -LiteralPath $Root).Path
$source = Join-Path $Root 'patch_payload\CatalogAttributeValueCanonicalizer.cs'
$destination = Join-Path $Root 'CadSemanticAssistant.Infrastructure.AI.OpenAI\NaturalLanguage\CatalogAttributeValueCanonicalizer.cs'
$backup = "$destination.bak.v17a2d"
$expectedPriorSha = 'd8e348f474029908c9cc52c74d09854d19ed6e06ebba0f50f3ec45a162eace06'
$expectedNewSha = '77365b402c2f4996df3543bd3ca31feaca0f3b2a7fdb518adf2ee4fe6d4a4b7d'

if (-not (Test-Path -LiteralPath $source -PathType Leaf)) {
    throw "No existe el payload A2D: $source"
}
if (-not (Test-Path -LiteralPath $destination -PathType Leaf)) {
    throw "No existe el normalizador A2B previo: $destination"
}

$payloadSha = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash.ToLowerInvariant()
if ($payloadSha -ne $expectedNewSha) {
    throw 'El payload A2D no coincide con su SHA-256 esperado; se detiene la instalacion.'
}
$currentSha = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
if ($currentSha -eq $expectedNewSha) {
    Write-Host 'ALREADY APPLIED: el normalizador A2D esta instalado.'
    exit 0
}
if ($currentSha -ne $expectedPriorSha) {
    throw ('El normalizador actual no coincide con A2B (SHA=' + $currentSha + '). ' +
        'No se sobrescribira codigo local modificado. Revisa las diferencias manualmente.')
}
if (Test-Path -LiteralPath $backup) {
    throw "Ya existe el backup $backup; inspeccionalo antes de continuar."
}

Copy-Item -LiteralPath $destination -Destination $backup -ErrorAction Stop
try {
    Copy-Item -LiteralPath $source -Destination $destination -Force -ErrorAction Stop
    $installedSha = (Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($installedSha -ne $expectedNewSha) {
        throw 'El archivo copiado no coincide con su SHA-256 esperado.'
    }
}
catch {
    Copy-Item -LiteralPath $backup -Destination $destination -Force
    throw
}

Write-Host "PATCH APPLIED: $destination"
Write-Host "BACKUP: $backup"
Write-Host 'A2D: no se modificaron el interprete, el prompt, el catalogo, los datasets congelados ni los informes.'
