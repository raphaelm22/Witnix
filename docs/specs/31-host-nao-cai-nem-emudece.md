---
title: Um erro passageiro não derruba o Host nem para a fila de transcrições
status: review
plan: docs/specs/plan.md#31
baseline: 0d96ceb
---

## Intent
O Host guarda a gravação, então não pode cair por um erro passageiro. Hoje há três caminhos para isso:
1. **O pipe.** Um cliente que conecta e sai na hora errada encerra o laço que aceita conexões e, com ele, o processo.
2. **A fila.** Se `jobs.json` estiver preso quando um job termina, o laço de jobs morre calado. Nenhuma transcrição roda até
   reiniciar, e a tela segue mostrando a anterior em andamento.
3. **Callbacks de `Timer`.** Uma exceção ali encerra o processo.

E nenhuma exceção fatal do Host fica no log.

## Evidência (testes descartáveis sobre o baseline, 2026-12-24)
- Quatro clientes conectando e saindo em sequência: `Ipc.ServeAsync` falhou com `IOException` após 8 conexões, em 0,4 s. No uso
  normal a janela é estreita, mas `Program.cs` espera por essa tarefa: a falha encerra o Host, mesmo gravando.
- `jobs.json` preso por 3 s no fim de um job: `RunAsync` terminou com erro, `CurrentJob` ficou na gravação já pronta e a segunda
  gravação, enfileirada depois, nunca rodou.

Pela leitura do código:
- `WorkerSupervisor.Kill` captura só `InvalidOperationException`, mas roda no `Timer` do watchdog. `AiProcess.Kill` já trata também
  `Win32Exception` e `AggregateException`.
- `JobQueue.Load` troca um JSON corrompido por uma fila vazia sem guardar cópia, e um arquivo preso impede o Host de abrir.
- `JobQueue.Enqueue` com `Save` falho deixa o item na lista sem acordar o laço.

## Code map
- `src/Witnix.Contracts/Ipc.cs:116-142` (`ServeAsync`: só trata `OperationCanceledException`)
- `src/Witnix.Host/Program.cs:57-58,121-122` · `src/Witnix.Worker/Program.cs:45` (usa o mesmo `ServeAsync`)
- `src/Witnix.Host/JobRunner.cs:25-78` (o `finally` das linhas 68-75) e `:299-306` (watchdog)
- `src/Witnix.Host/JobQueue.cs:19-62`
- `src/Witnix.Host/WorkerSupervisor.cs:151-163` · `AiProcess.cs:52-62` (modelo)
- `src/Witnix.Host/HostLog.cs` · `src/Witnix.App/AppLog.cs:28-36` (modelo de `Hook`)

## Approach
1. `ServeAsync`: `IOException` ao esperar um cliente descarta aquela instância e volta ao laço. Falha ao criar o pipe pela primeira
   vez continua fatal. Falhas seguidas esperam um pouco entre tentativas, sem laço apertado.
2. `JobQueue`: a memória é a verdade. `Save` que falha é registrado e refeito na próxima mudança e por nova tentativa. `Enqueue`
   sempre acorda o laço. `Load` usa a leitura com espera do item 19 e guarda `.bak` de um arquivo corrompido.
3. `JobRunner`: nada que o `finally` faça encerra o laço, e `SetJob(null)` roda sempre.
4. `Kill` trata as mesmas exceções que `AiProcess.Kill`. Todo callback de `Timer` do Host tem proteção que registra no log.
5. `HostLog.Hook`, igual ao do app: registra exceção não tratada e exceção de tarefa não observada.

## Boundaries
- Sem mudar o formato de `jobs.json` nem o contrato.
- O pipe continua restrito ao usuário atual.
- Os logs continuam sem texto de reunião e sem nomes de falantes.

## Edge cases
| Caso | Esperado |
|---|---|
| Cliente conecta e sai antes do Hello | o Host continua atendendo; a gravação não é afetada |
| `jobs.json` preso ao terminar um job | o próximo roda; o arquivo é acertado quando for solto |
| `jobs.json` preso e o Host morre antes de acertar | o job pronto pode rodar de novo; nenhum se perde |
| `jobs.json` corrompido na abertura | `.bak`, fila vazia, linha no log |
| `jobs.json` preso na abertura | espera e tenta de novo, como as configurações no item 19 |
| O Worker não pode ser morto (acesso negado) | log; o job termina com erro e o Host segue |
| Exceção no aviso de silêncio | log; a próxima verificação roda |

## Acceptance
- 15 s de clientes conectando e saindo não encerram `ServeAsync`, e um cliente normal conecta depois.
- Com `jobs.json` preso no fim de um job, o job seguinte roda e `CurrentJob` fica vazio.
- Uma exceção não tratada no Host aparece em `host-AAAAMMDD.log`.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%.

## Implementation notes
- `ServeAsync`: só o primeiro pipe que não pode ser criado é fatal. Após 3 falhas seguidas, espera crescente até 500 ms. A 20ª falha seguida vai para o log (parâmetro opcional `failing`).
- `JobQueue`: `Save` que falha é refeito na próxima mudança e a cada 1 s. Se o arquivo seguir preso na abertura, o Host abre com a fila vazia e junta os jobs do disco (à frente) quando conseguir ler.
- `HostLog.Guarded` protege os callbacks de `Timer` de `Program.cs`, do watchdog e da fila.
- Ficou de fora: o `levelTimer` de `RecordingSession.cs` (arquivo em mudança em outra frente) segue sem proteção.
- Sem teste automático: `Kill` com acesso negado, e uma exceção não tratada de verdade (só o tratador é testado).
