---
title: Cancelar uma transcrição não interrompe a que está ao vivo, e erro de arquivo não vira erro de GPU
status: review
plan: docs/specs/plan.md#37
baseline: 0d96ceb
---

## Intent
O job e a transcrição ao vivo usam o mesmo Worker.
1. **Cancelar um job mata o Worker para os dois.** A transcrição ao vivo da reunião em curso para de vez, e o que ela já tinha
   feito é descartado. O ADR-05 diz o contrário: ela "recomeça do último trecho já transcrito".
2. **Erro de arquivo é tratado como falha do Worker.** Pasta presa, disco cheio ou gravação sem áudio refazem o job inteiro na CPU,
   que é bem mais lenta, para falhar de novo no mesmo ponto.

## Evidência (só leitura do código; não reproduzido)
- `LiveTranscription.LoopAsync:116-119`: qualquer exceção termina o laço e marca `Failed`.
- `JobRunner.LiveResultAsync:278-283`: com `Failed`, o resultado ao vivo é ignorado e o job refaz tudo.
- `JobRunner.IsWorkerFailure:116-118` inclui `IOException`, e `FileNotFoundException` ("The recording has no audio.") é uma delas.
- O Worker é morto por `JobRunner.cs:43` (sair), `:98` (cancelar) e `:304` (watchdog).

## Code map
- `src/Witnix.Host/LiveTranscription.cs:88-120`, com `Snapshot` e `Progress` em `:52-57`
- `src/Witnix.Host/JobRunner.cs:93-129,278-318`
- `src/Witnix.Host/WorkerSupervisor.cs:91-104` (`EnsureRunningAsync` já sobe outro Worker)
- `docs/arquitetura/README.md`: ADR-05 e seção 6 ("A transcrição ao vivo falha")

## Approach
1. No laço ao vivo, a perda do Worker (conexão perdida, objeto descartado) não encerra: a próxima passada pede outro Worker e segue
   de `doneUntil`. Após 3 falhas seguidas, para e marca `Failed`. Uma passada que dá certo zera a conta.
2. Mesmo com `Failed`, o que foi concluído vale: um passo interrompido nunca é aplicado, então os trechos e `doneUntil` são
   coerentes. O job transcreve só o resto.
3. Uma exceção própria para "o Worker se perdeu", lançada onde o Host fala com ele (`AcquireAsync`, `Watched`). Só ela e o
   tempo esgotado levam à tentativa na CPU. Erros de arquivo falham na hora, com a mensagem deles.

## Boundaries
- Cancelar continua imediato, matando o processo (ADR-01).
- Uma tentativa na CPU por job, como hoje.
- O resultado ao vivo continua sendo descartado se o modelo ou o idioma mudou, se hoje já for assim: conferir antes.
- Sem mudar o contrato.

## Edge cases
| Caso | Esperado |
|---|---|
| Cancelar um job com reunião ao vivo | o job para; o texto ao vivo segue após recarregar o modelo, sem repetir nem pular trechos |
| Watchdog mata o Worker | idem |
| Excluir uma gravação com job em andamento | idem |
| O Worker cai 3 vezes seguidas ao vivo | para e avisa; o job no fim usa o que foi feito |
| Gravação sem áudio | falha na hora, sem "tentando na CPU" |
| `transcript.json` preso ao salvar | erro de arquivo no job, sem refazer a transcrição |
| O Worker cai no meio de um job | uma tentativa na CPU, como hoje |

## Acceptance
- Há teste de cancelamento com transcrição ao vivo ativa, com um Worker falso, e de cada tipo de erro indo para o caminho certo.
- O documento de arquitetura deixa de se contradizer nesse ponto (junto com o item 41, se vier antes).

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Teste com o Worker real usa a GPU: perguntar ao autor antes.

## Implementation notes
- `WorkerLostException` sai de `AcquireAsync` e `Watched`. Só ela, o tempo esgotado e um cancelamento que ninguém pediu levam à tentativa na CPU.
- Ao vivo: até 2 perdas seguidas são toleradas, a 3ª marca `Failed`. O resultado concluído é usado pelo job, e religar o ao vivo também continua dele.
- Modelo ou idioma trocados não descartam o resultado ao vivo hoje, e isso não mudou.
- A retentativa na CPU continua transcrevendo tudo, sem o resultado ao vivo, como antes.
- O "para e avisa" é o que já existia: `LiveTranscribing` volta a falso e vai para o log.
- Seams de teste: `WorkerSupervisor.StandIn`, o intervalo de `LiveTranscription` e `HostCore.AddLive`.
- Não verificado: Worker real (usa GPU).
