---
title: Pastas no MCP
status: done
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

## Implementation notes
- Lista: coluna `| folder: Clientes/Acme`. Detalhes: `folder:` é a pasta virtual; o caminho em disco passou a `directory:` (tecnico.md A4).
- O filtro não usa `FolderPath.Parse`: este corta em 3 níveis, e uma pasta mais funda deve dar lista vazia. Só separadores ou espaços contam como vazio.
- A reunião em gravação também respeita o filtro e mostra a pasta.
- Documentação: descrições das tools, instruções do servidor e README.
