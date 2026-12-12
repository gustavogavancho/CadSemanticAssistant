param(
    [string] $Root = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$path = Join-Path $Root 'CadSemanticAssistant.Infrastructure.AI.OpenAI\NaturalLanguage\OpenAiBlockInsertionIntentInterpreter.cs'
if (-not (Test-Path -LiteralPath $path)) {
    throw "No se encuentra el intérprete: $path"
}

$text = [System.IO.File]::ReadAllText($path)
$anchor = 'BlockInsertionRequest request = ParseResponse(json, utterance);'
$added = 'request = CatalogAttributeValueCanonicalizer.Normalize(request, catalog).Request;'

if ($text.Contains($added)) {
    Write-Host 'ALREADY APPLIED: normalización de valores de catálogo.'
    exit 0
}

$occurrences = ([regex]::Matches($text, [regex]::Escape($anchor))).Count
if ($occurrences -ne 1) {
    throw "Se esperaba un único punto de integración, encontrados $occurrences. No se modificó ningún archivo."
}

$backup = "$path.bak.v17a2b"
if (-not (Test-Path -LiteralPath $backup)) {
    [System.IO.File]::Copy($path, $backup)
}
$newline = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
$replacement = $anchor + $newline + '        ' + $added
$updated = $text.Replace($anchor, $replacement)
[System.IO.File]::WriteAllText($path, $updated, ([System.Text.UTF8Encoding]::new($false)))
Write-Host "PATCH APPLIED: $path"
Write-Host "BACKUP: $backup"
Write-Host 'No se ha cambiado el prompt, el dataset congelado ni las pruebas históricas.'
