---
title: Pastas no MCP
status: in-progress
plan: docs/specs/plan.md#12
---

## Intent
A IA conectada pelo MCP enxerga a pasta de cada gravação e filtra por ela.

## Code map
- `src/Witnix.Mcp/`, `src/Witnix.Core/Recordings/{FolderPath,FolderList,RecordingMetadata}` · `redesign/fatias-e-aceite.md` F9

## Boundaries
- Só leitura: a IA não cria, move nem apaga pastas. Sem mudança no contrato IPC nem no App. NativeAOT.

## Edge cases
| Caso | Esperado |
|---|---|
| `folder` ausente ou inválido no metadata | gravação aparece, sem pasta |
| Filtro por `folder` | inclui subpastas; ignora maiúsculas e acentos; "Cli" não casa "Clientes" |
| Filtro vazio ou ausente | comportamento atual |
| Pasta inexistente | lista vazia, sem erro |

## Acceptance
- `list_recordings` e os detalhes mostram a pasta; `list_recordings` aceita `folder`.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
