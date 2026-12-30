---
title: Uma gravação interrompida nunca impede o Witnix de abrir, nem perde os microfones
status: review
plan: docs/specs/plan.md#28
baseline: 0d96ceb
---

## Intent
Ao abrir, o Host recupera as gravações que uma queda deixou sem fim. Hoje isso tem três defeitos:
1. **Uma gravação ruim bloqueia tudo.** Se uma faixa não puder ser lida, a exceção sai de `RecoverAsync` e o Host termina, em
   toda abertura. As outras gravações interrompidas também não são recuperadas.
2. **Com dois microfones, os dois se perdem.** A recuperação procura só `mic_audio.wav` e `system_audio.wav`, mas durante a
   gravação os microfones estão em `mic1_raw.wav` e `mic2_raw.wav`.
3. **O pipe espera a mixagem.** O Host só atende o app depois de recuperar tudo, e o app desiste em 30 s.

## Evidência (testes descartáveis sobre o baseline, 2026-12-24)
- `mic_audio.wav` com 0 byte: `InvalidDataException: not a WAV file` sai de `RecoverAsync`; a gravação seguinte, boa, continua aberta.
- Dois microfones com som e a faixa do sistema: o resultado tem só a faixa do sistema (pico 0,00), e a gravação é fechada.
- Dois microfones sem a faixa do sistema: a gravação é fechada com duração 0, sem áudio e fora da fila. Os `mic*_raw.wav` ficam na pasta.

## Code map
- `src/Witnix.Host/Program.cs:56` (`await core.RecoverAsync()` antes de `Ipc.ServeAsync`, linha 121)
- `src/Witnix.Host/HostCore.cs:1204-1243` (`RecoverAsync`; só `LoadMetadata` tem `catch`)
- `src/Witnix.Host/HostCore.cs:1287-1303` (`RecoverPart`: mesmo defeito dos dois microfones, para uma parte continuada)
- `src/Witnix.Host/HostCore.cs:1259-1283` (`TryJoinPendingPartAsync`: modelo de uso do `recordingGate`)
- `src/Witnix.Audio/Capture.cs:185-206` (`StopAsync`: a mixagem certa, com os dois microfones)
- `src/Witnix.Audio/WavJoiner.cs:141` (`Frames`: duração sem ler o áudio todo)

## Approach
1. Tirar de `RecordingCapture.StopAsync` a parte que vai das faixas em disco ao mapa de arquivos (junta os `mic*_raw`, mixa o
   combinado) e usá-la também em `RecoverAsync` e `RecoverPart`.
2. Antes de servir o pipe, só listar as pastas com metadata sem fim. Depois de servir, recuperar essa lista, uma gravação por
   vez, cada uma com o `recordingGate` e o próprio `try/catch`. A lista vem antes para nunca incluir uma gravação que começou agora.
3. Duração por `WavJoiner.Frames`, no lugar de ler o combinado inteiro.
4. `NotifyRecordingChanged` ao fim de cada uma, porque o app já pode estar aberto.

## Boundaries
- Nenhum arquivo de áudio é apagado antes de a mixagem que o substitui estar completa no disco.
- Sem mudar formato, contrato IPC nem telas.
- Fora: consertar gravações já recuperadas sem os microfones. Os `mic*_raw.wav` delas continuam na pasta (a decidir com o autor).
- Fora: a memória gasta pela mixagem (item 36).

## Edge cases
| Caso | Esperado |
|---|---|
| Faixa ilegível (0 byte, cabeçalho inválido) e outra boa | recupera com a boa; a ilegível fica no disco e no log |
| Todas as faixas ilegíveis | gravação fechada como recuperada, sem áudio; arquivos intactos; log |
| Disco cheio ou arquivo preso ao mixar | a gravação continua aberta e é tentada na próxima abertura; as outras seguem |
| Só um dos dois `mic*_raw` existe | vira a faixa do microfone |
| Queda entre criar `mic_audio.wav` e apagar os `mic*_raw` | não soma o áudio duas vezes |
| Parte continuada com dois microfones | as duas faixas entram na junção |
| O usuário começa a gravar durante a recuperação | começa normalmente, no máximo após a recuperação em curso |
| O usuário exclui a gravação antes da vez dela | é pulada, sem erro |

## Acceptance
- Com uma gravação interrompida ilegível, o app abre e as demais são recuperadas.
- Uma queda durante uma gravação com dois microfones recupera os dois, em gravação nova e em parte continuada.
- O app conecta sem esperar a mixagem.
- Há um teste para cada um dos três defeitos, que falha antes e passa depois.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%.
- À mão: gravar com dois microfones, encerrar o `Witnix.Host` pelo Gerenciador de Tarefas, abrir de novo e ouvir o resultado.

## Implementation notes
- `RecordingCapture.FinishTracks(dir)` (Audio) é a rotina única "faixas em disco -> arquivos", usada no Stop e na recuperação.
- Para o item 35: `HostCore.FinishFromDisk(rec, meta)` fecha uma gravação aberta (nova ou parte continuada). Quem chama segura o
  `recordingGate`. Marca `recovered` e usa a data da pasta como fim; se o Stop com falha precisar de outro fim, passar por parâmetro.
- A fila de jobs só começa depois da recuperação (como antes); o pipe não espera.
- `WavMixer` passou a copiar a faixa única por `.tmp`, para `mic_audio.wav` só existir completo.
- Faixa ilegível de parte continuada é movida para a pasta da gravação (`part_N_<arquivo>`) antes de a pasta da parte sair.
- Fora: gravações já recuperadas sem os microfones; `stopped_at` da recuperação continua como antes (data da pasta, depois da mixagem).
- Não verificado: a ordem em `Program.cs` não tem teste (só `RecoverAsync`), teste à mão com o Gerenciador de Tarefas e cobertura.
