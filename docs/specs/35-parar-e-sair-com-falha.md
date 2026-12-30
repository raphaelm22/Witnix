---
title: Parar ou sair com o arquivo preso não deixa a gravação perdida nem o Host para trás
status: review
plan: docs/specs/plan.md#35
baseline: 0d96ceb
---

## Intent
Quando o Stop falha (metadata preso por antivírus ou sincronização, disco cheio), dois casos ficam mal resolvidos:
1. **Sair.** O app fecha, mas o Host continua vivo e sem janela. Ele pode até começar a gravar outra reunião sozinho.
2. **Gravação nova.** Ela fica aberta no disco e só é salva na próxima abertura do Host. Uma parte continuada já tem novas
   tentativas; uma gravação nova não tem.

## Evidência (teste descartável sobre o baseline, 2026-12-24)
Com `metadata.json` preso, `ShutdownAsync` lançou `IOException`; o Host não encerrou, o estado ficou `Idle`, a gravação continuou
aberta no disco e `LastError` ficou vazio. O app ignora esse erro (`MainWindow.axaml.cs:621`) e fecha.

## Code map
- `src/Witnix.Host/HostCore.cs:1172-1176` (`ShutdownAsync`: `exit.Cancel()` só roda se o Stop der certo)
- `src/Witnix.Host/HostCore.cs:253-314` (`StopRecordingAsync`; o `catch` da linha 272 só vale para continuação)
- `src/Witnix.Host/HostCore.cs:1245-1283` (`PartRetryDelays`, `RetryPendingPartAsync`, `TryJoinPendingPartAsync`)
- `src/Witnix.Host/RecordingSession.cs:236` (`StopAsync`)
- `src/Witnix.App/Views/MainWindow.axaml.cs:607-628` (`QuitAsync`), `:570-589`

## Approach
1. `ShutdownAsync` sempre encerra o Host. Uma falha no Stop vai para o log; as faixas já estão no disco, e a próxima abertura
   termina a gravação (item 28).
2. Um Stop falho de gravação nova segue o caminho da parte continuada: as faixas ficam, o app é avisado com uma mensagem clara, e o
   Host tenta de novo em 15 s, 1 min e 5 min, com a mesma rotina do item 28.
3. O nome da reunião e o corte do fim (`meetingGoneAt`) valem também quando a nova tentativa conclui.

## Boundaries
- Depende do item 28 (rotina única de terminar uma gravação a partir do disco).
- Descartar continua descartando: uma gravação descartada nunca volta por nova tentativa.
- O encerramento não espera as novas tentativas.

## Edge cases
| Caso | Esperado |
|---|---|
| Sair com metadata preso | os processos encerram; a próxima abertura salva a gravação |
| Parar com metadata preso por alguns segundos | a gravação aparece pronta em até ~15 s, sem reabrir o app |
| Parar com disco cheio | mensagem; faixas intactas; novas tentativas |
| Nova gravação iniciada entre as tentativas | não é afetada |
| O usuário exclui a gravação pendente | as tentativas param |
| Gravação curta demais, abaixo do mínimo, com falha | é descartada, como hoje, quando a tentativa conclui |
| Desligar o Windows ou o Mac durante a falha | o Host encerra dentro do prazo |

## Acceptance
- Após "Sair", nenhum processo do Witnix continua aberto, mesmo com o Stop falhando.
- Um arquivo preso por menos de 5 min não exige reabrir o app.
- Há teste para os dois casos, que falha antes e passa depois.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%.

## Implementation notes
- A tentativa roda de novo o `RecordingSession.StopAsync` da própria sessão (idempotente), não a rotina de disco do item 28: assim
  valem a hora real do Stop, as pausas, o nome da reunião e o corte do fim. Por isso a gravação **não** é marcada `recovered`
  (nada foi estimado). A rotina de disco continua para a abertura do Host e para a parte descartada que ficou listada.
- Depois que o app sai (ou após a última tentativa), a próxima abertura termina pela rotina do item 28: `recovered`, sem as pausas
  nem o nome. O corte do fim já está nas faixas.
- A tentativa nunca recria o `metadata.json`: gravação excluída encerra as tentativas.
- Descartar com falha na mixagem descarta mesmo assim.
- Uma parte continuada descartada ganha o arquivo `discarded` na pasta dela, apagado por último: a nova tentativa e a próxima
  abertura só apagam a pasta e tiram a parte, sem juntá-la.
- Uma gravação ainda aberta (Stop pendente) não entra na fila de transcrição; a nova tentativa que conclui a enfileira.
- Parada automática que falha (fim ou troca de reunião) aparece em `LastError`; a tentativa bem-sucedida o limpa.
- O encerramento não espera os intervalos entre tentativas; uma tentativa já em andamento termina antes.
