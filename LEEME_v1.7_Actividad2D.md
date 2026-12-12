# CadSemanticAssistant v1.7 — Actividad 2D: corrección conservadora de MODE y aclaración de COLOR

**Tipo:** parche incremental sobre A2B/A2C. **No ejecuta la API**; no toca AutoCAD, el prompt, los conjuntos congelados ni los resultados anteriores.

## 1. Diagnóstico basado en la salida real A2C

| Caso | Valor interpretado | Resultado canónico esperado | Motivo |
|---|---|---|---|
| RG-011 | `MODE=emisión constante` | `Steady` | Alias compuesto, no reconocido en A2B |
| RG-012 | `MODE=destello parpadeante` | `Flash` | Alias compuesto |
| RG-013 | `MODE=señal continua` | `Steady` | Alias compuesto |
| RG-018 | `MODE=parpadea` | `Flash` | Forma verbal |
| RG-033 | `MODE=luz fija` | `Steady` | Alias compuesto |
| RG-024 | `unsupportedRequirements=["deja pendiente el color"]` | `[]` | El usuario pidió dejar `COLOR` ausente; no es una restricción geométrica |

## 2. Alcance y garantías del cambio

- La tabla de `MODE` reconoce expresiones **completas**, tras eliminar tildes, normalizar mayúsculas y espacios. **No utiliza coincidencias por subcadena**: `sin emisión constante`, `no parpadea` o `emisión constante o parpadeante` permanecen sin convertir.
- Igual que A2B, **solo convierte si el catálogo permite el valor de destino**. Nunca añade atributos ausentes.
- El marcador `deja pendiente el color` se elimina de `UnsupportedRequirements` únicamente si (1) es `BEACON_A`; (2) el catálogo contiene `COLOR`; (3) `COLOR` no está presente; (4) el marcador es exactamente ese texto; y (5) la instrucción original contiene una cláusula afirmativa que lo respalda. Las demás restricciones sobreviven intactas.
- El resultado contiene `RemovedNonConstraints` para auditar las eliminaciones justificadas.
- Se **sustituye solo el normalizador** `CatalogAttributeValueCanonicalizer.cs` y se añade una clase de pruebas. **No ejecutar de nuevo el instalador A2B**: el intérprete ya contiene la llamada a `CatalogAttributeValueCanonicalizer.Normalize`.

## 3. Instalación segura

Extraer el ZIP en la raíz:

```powershell
cd D:\repos\TFM\CadSemanticAssistant
powershell -ExecutionPolicy Bypass -File .\scripts\Apply-NlCanonicalizationA2D.ps1
```

El instalador copia `patch_payload\CatalogAttributeValueCanonicalizer.cs` al proyecto correspondiente tras comprobar los SHA-256, creando `CatalogAttributeValueCanonicalizer.cs.bak.v17a2d`. Si el archivo original difiere de A2B porque contiene cambios propios, **el instalador se detiene sin sobrescribirlos**. El instalador es idempotente.

## 4. Compilación y pruebas

```powershell
dotnet build .\CadSemanticAssistant.Infrastructure.AI.OpenAI\CadSemanticAssistant.Infrastructure.AI.OpenAI.csproj

dotnet test .\CadSemanticAssistant.Tests\CadSemanticAssistant.Tests.csproj --filter "FullyQualifiedName~CatalogAttributeValueCanonicalizerA2DTests"

dotnet test .\CadSemanticAssistant.Tests\CadSemanticAssistant.Tests.csproj
```

No se necesitan claves, AutoCAD ni llamadas a la API. Envía los resúmenes de pruebas para validar A2D. La advertencia conocida IDE0005 no implica una prueba fallida.

## 5. Integridad académica y siguiente experimento

Conservar **sin editar**:
- A2 (`CSA-NL-HO-v1.7-A2`): 45/48, 93,75 %.
- A2C (`CSA-NL-REG-v1.7-A2C`): 30/36, 83,33 %.
- Los locks, datasets, resultados brutos, manifiestos, hashes e informes auditados.

Estas pruebas son **regresión retrospectiva con casos ya vistos**; superar seis pruebas aquí NO modifica la precisión publicada de A2C ni prueba generalización. El siguiente experimento, si se desea estimar la mejora real, requiere nuevos ejemplos previamente congelados y revisión independiente de etiquetas. Evita reutilizar `RunId=primary-medium` o sobrescribir resultados anteriores.

## 6. Seguridad

Nunca pegues una clave `OPENAI_API_KEY` en mensajes, informes, scripts o archivos compartidos. Revoca cualquier clave expuesta anteriormente y genera una nueva.

## Contenido del ZIP

- `patch_payload/CatalogAttributeValueCanonicalizer.cs`
- `scripts/Apply-NlCanonicalizationA2D.ps1`
- `CadSemanticAssistant.Tests/NaturalLanguage/CatalogAttributeValueCanonicalizerA2DTests.cs`
- `docs/evaluacion/ANALISIS_A2D_ERRORES_MODE_Y_COLOR.md`
- `MANIFEST.v1.7_Actividad2D.json`
