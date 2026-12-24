---
title: A captura continua depois de o dispositivo cair ou o computador suspender
status: review
plan: docs/specs/plan.md#30
baseline: 0d96ceb
---

## Intent
Dois casos em que a gravação no Windows fica errada sem aviso:
1. **O som do sistema para e não volta.** Quando a captura do microfone termina sozinha, ele é reaberto a cada 2 s. A do som
   do sistema não: a faixa segue sendo preenchida com silêncio até o Stop, e ninguém é avisado.
2. **A suspensão vira silêncio.** Se o computador suspender durante a gravação, ao voltar o Host cria de uma vez um bloco de
   silêncio do tamanho da suspensão. Suspensões longas travam a captura por minutos e podem esgotar a memória.

## Evidência
**Som do sistema (só leitura do código; não reproduzido):**
- `Stalled` exclui `loopback`, e `Watch` retorna logo após preencher o silêncio, sem olhar `ended`.
- `Follow` só age se o dispositivo desejado mudar, e nem existe quando a saída foi escolhida. O app sempre envia `Output?.Id`
  (`MainViewModel.StartAsync`), então nas gravações iniciadas pelo botão ele não existe.
- O aviso `SystemAudioSilent` só cobre "nada chegou desde o início".

**Suspensão:**
- O `Stopwatch` conta o tempo suspenso no Windows. Numa máquina de uso normal: 1.099.481 s pelo `Stopwatch` contra 714.403 s por
  `QueryUnbiasedInterruptTime` desde a partida.
- Bloco de silêncio a 48 kHz, medido em teste: 1 min custa 2,5 s e 57 MB; 3 min custam 7,1 s e 214 MB, dentro da trava da faixa.
- Extrapolando, 8 h pedem um vetor de ~5,5 GB e ~19 min de processamento. A suspensão real não foi testada.

## Code map
- `src/Witnix.Platform.Windows/WasapiSources.cs`: `:75` (relógio), `:89` (`Stalled`), `:189-194` (`RecordingStopped`),
  `:200-216` (`Watch`), `:218-266` (`Reopen`), `:284-285` e `:292-299` (silêncio), `:327` (cauda)
- `src/Witnix.Platform.Windows/ProcessLoopbackSource.cs:25,58,91-93` (mesmo relógio)
- `src/Witnix.Host/RecordingSession.cs:205-230` (`Recorded` pelo `DateTime.UtcNow`; `SetPaused` e os trechos)
- `src/Witnix.Host/HostCore.cs:573-585` e `Program.cs:58` (verificação de 1 s)
- `src/Witnix.Platform.Mac/CaptureSources.cs:196-240` (referência: no Mac toda fonte parada é reaberta)

## Approach
1. `Watch` também reabre o loopback quando `ended` for verdadeiro, com o mesmo intervalo do microfone. Ausência de pacotes
   continua normal para o loopback e não conta como parada.
2. O `HostState` ganha o sinal de "som do sistema interrompido", com aviso próprio, como `MicStalled`.
3. As fontes do Windows medem o tempo com um relógio que não conta a suspensão (`QueryUnbiasedInterruptTime`).
4. A verificação de 1 s compara os dois relógios. Uma diferença acima de 5 s é uma suspensão, tratada como pausa: entra em
   `PausedSeconds` e abre um trecho novo. Assim o cronômetro, a duração e as partes continuam certos.
5. O silêncio é emitido em blocos de até 1 s, para nenhuma lacuna alocar um vetor grande.

## Boundaries
- As faixas continuam alinhadas entre si: todas usam o mesmo relógio.
- Sem impedir o computador de suspender.
- O Mac não muda, salvo o que for compartilhado. Confirmar lá se o `Stopwatch` conta a suspensão.
- O contrato IPC sobe uma versão.

## Edge cases
| Caso | Esperado |
|---|---|
| Fone desligado e religado, saída escolhida pelo usuário | reabre; o intervalo vira silêncio e o resto é gravado |
| Saída removida de vez | vai para a saída padrão, como o microfone já faz |
| Nenhuma saída disponível | tenta a cada 2 s, com aviso; o microfone segue gravando |
| Nada tocando por muito tempo | nenhuma reabertura e nenhum aviso |
| Suspensão de 1 min ou de 8 h | nada do tempo suspenso no áudio nem na duração; captura volta em segundos |
| Suspensão com a gravação já pausada | uma pausa só |
| Suspensão com captura por aplicativo | idem, com as faixas alinhadas |
| Transcrição ao vivo ligada durante a suspensão | continua de onde parou, com horários certos |

## Acceptance
- A captura do som do sistema que termina sozinha volta sem ação do usuário.
- Uma suspensão não aumenta a duração nem o tamanho da gravação.
- Há testes com relógio e fonte falsos para a reabertura, para a suspensão e para o silêncio em blocos.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- À mão, no Windows, com som tocando: (a) desligar e religar um fone Bluetooth; (b) trocar o formato do dispositivo no painel de
  som; (c) fechar a tampa por 2 min e por 30 min. Conferir se `QueryUnbiasedInterruptTime` exclui também a espera moderna (S0).

## Implementation notes
- The decisions are in `Witnix.Audio` with injected clocks: `StreamHealth` (stalled, reopen every 2 s), `Silence.Emit`
  (blocks of at most 1 s), `AwakeClock` and `SuspendDetector`. The Host compares the clocks every second, and also before a
  pause and at Stop, so a suspension not yet seen is still left out. A difference of 5 s or less is ignored.
- A chosen output that is unplugged gives way to the default one and is returned to when it comes back. Without that the rest
  of the meeting would stay on the speakers.
- `HostState.SystemStalled` with `warning.system_stalled`; the floating bar's triangle shows it too.
- Per-app capture (`ProcessLoopbackSource`) uses the awake clock and blocks; a process's stream that ends is opened again
  every 2 s (`KeptStreams`), and the source shows as stalled meanwhile.
- While the chosen output is not active, the capture follows the current default (`DeviceChoice.Output`). A device that is
  still opening is not opened again (`StreamHealth.Opening`/`Opened`).
- Mac: no change in its sources. .NET's `Stopwatch` there is `CLOCK_UPTIME_RAW` (runtime, `src/native/minipal/time.c`), which
  does not count sleep, so `AwakeClock` uses it; the Host's suspension handling applies there too. A Mac system tap that
  stalls now also shows the warning. Neither was run on a Mac.
- To check by hand on Windows, with sound playing: (a) turn a Bluetooth headset off and on, with the output chosen in the app;
  (b) change the device's format in the sound panel; (c) disable every output, then enable one; (d) close the lid for 2 min and
  for 30 min, with system and with per-app capture, and with live transcription on. See in the log that the suspension was
  noticed: whether `QueryUnbiasedInterruptTime` excludes modern standby (S0) is not verified.
