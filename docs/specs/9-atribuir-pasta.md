---
title: Atribuir pasta ("Mover para...")
status: in-progress
plan: docs/specs/plan.md#9
---

## Intent
Cada gravação pode morar numa pasta virtual. Base das Pastas; utilizável antes da árvore (item 11).

## Code map
- `src/Witnix.Core/Recordings/` (`FolderPath`, `folders.json`), Host (`RecordingStore`), contrato IPC, App (menu da linha, cabeçalho)
- `redesign/tecnico.md` D1, D2, D7 · `redesign/fatias-e-aceite.md` F6 (critérios 3 a 5)

## Boundaries
- Nada se move no disco. `"folder"` no metadata (ausente = Sem pasta) é a verdade; `folders.json` só lista pastas.
- Escrita só pelo Host. Sem árvore, alternância, renomear/apagar pasta (itens 11 e 15) nem MCP (12). Chaves desconhecidas preservadas.

## Edge cases
| Caso | Esperado |
|---|---|
| Gravação nova (manual ou automática) / continuada | Sem pasta / mantém a pasta |
| Mover durante gravação ou transcrição | sobrevive ao fim |
| Criar pasta no "Mover para..." | 1 a 3 níveis, até 60 caracteres por nome, sem `\`; duplicada sem diferenciar maiúsculas reaproveita |
| `folders.json` ausente, corrompido ou preso | pastas com gravações continuam; nunca gravar vazio sobre arquivo ilegível |
| `folder` inválido no metadata | gravação nunca some; normaliza |
| Desfazer o mover | volta à pasta anterior |

## Acceptance
- Mover uma gravação (ou várias selecionadas) para pasta existente ou nova, pelo menu e pelo cabeçalho, com aviso e Desfazer.
- O cabeçalho mostra a pasta. Nenhum arquivo de áudio ou pasta de gravação muda de lugar.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%.
