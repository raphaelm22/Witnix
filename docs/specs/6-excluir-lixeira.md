---
title: Excluir para a Lixeira
status: in-progress
plan: docs/specs/plan.md#6
---

## Intent
Excluir uma gravação manda a pasta inteira para a Lixeira do Windows; dá para restaurar e ela volta completa.

## Code map
- `src/Witnix.Host/HostCore.cs` (Delete, DeleteFiles, DiscardFolder), contrato IPC, confirmação no App
- `redesign/tecnico.md` D5 e SP2 · `redesign/fatias-e-aceite.md` F5 · spike em scratchpad `spike-lixeira/`

## Boundaries
- No Host, `IFileOperation` com interop gerado (`[GeneratedComInterface]`), STA, sink que recusa sem `TSF_DELETE_RECYCLE_IF_POSSIBLE`.
- Sem "Desfazer". Descartar gravação em andamento e gravação curta demais continuam exclusão direta.
- O contrato IPC sobe de versão. Testes não podem encher a Lixeira do usuário: a chamada ao Shell é substituível.

## Edge cases
| Caso | Esperado |
|---|---|
| Disco local | pasta inteira vai como um item; metadata não é apagado antes |
| Sem Lixeira (rede, removível) ou acima da cota / `NukeOnDelete` | pergunta "Excluir definitivamente?"; só apaga com o sim |
| Arquivo preso (player, sincronização) | nada muda, gravação fica na lista, erro visível; o app solta o player antes |
| Vários itens e um falha | os outros seguem; a lista reflete o disco |
| Gravação em andamento ou na fila de job | comportamento atual preservado |

## Acceptance
- Gravação excluída aparece na Lixeira e, restaurada, volta com metadata, texto e áudio.
- Nenhuma exclusão definitiva sem confirmação explícita.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%. Publish NativeAOT.

## Implementation Notes
Adiado (revisão):
- Com um `metadata.json` corrompido, a lista pode ser relida a cada ativação da janela.
- O sucesso no Shell real não tem teste automatizado (conferido à mão uma vez; restaurar pelo Explorer, não).
