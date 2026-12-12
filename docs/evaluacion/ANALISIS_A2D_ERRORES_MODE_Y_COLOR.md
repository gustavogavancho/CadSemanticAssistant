# Evidencia de diagnóstico retrospectivo: v1.7/A2C → A2D

## Resultados originales (sin cambios)

- Dataset `CSA-NL-REG-v1.7-A2C`, 36 casos, 1 repetición, 0 errores API.
- Coincidencia completa: 30/36 (83,33 %).
- Exactitud por campo: 358/364 (98,35 %).
- `COLOR`: 18/18 correctos.
- `MODE`: 12/17 correctos.
- Protección de ambigüedad: 3/3.

## Causas observadas

| Caso | Entrada interpretada | Oráculo | Cambio determinista A2D |
|---|---|---|---|
| RG-011 | MODE=`emisión constante` | Steady | Coincidencia exacta de alias compuesto |
| RG-012 | MODE=`destello parpadeante` | Flash | Coincidencia exacta de alias compuesto |
| RG-013 | MODE=`señal continua` | Steady | Coincidencia exacta de alias compuesto |
| RG-018 | MODE=`parpadea` | Flash | Coincidencia exacta de forma verbal |
| RG-033 | MODE=`luz fija` | Steady | Coincidencia exacta de alias compuesto |
| RG-024 | unsupported=`deja pendiente el color` | Ninguna restricción adicional | Eliminación específica, con verificación de texto y atributo COLOR ausente |

Los errores no demuestran una clasificación incorrecta de la intención ni del modelo. El mecanismo A2D no intenta reinterpretar todo el lenguaje natural mediante heurísticas amplias.

## Límites

- Las pruebas A2D incluyen estos seis ejemplos conocidos; son **pruebas de corrección**, no evaluación en ciego.
- No se calculan nuevos porcentajes de precisión a partir del benchmark congelado.
- Los valores negativos (`no parpadea`, `sin emisión constante`) permanecen sin convertir; la validación semántica decidirá si son admisibles.
- El filtro de omisiones es deliberadamente conservador: otros modos válidos de expresar un atributo pendiente pueden seguir siendo registrados como requisitos no soportados, hasta que se definan reglas y pruebas adicionales.
- Seguridad de AutoCAD y pruebas transaccionales A4 son independientes de esta corrección lingüística.
