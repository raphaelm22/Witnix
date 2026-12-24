---
title: Se o disco parar de aceitar a gravação, o usuário fica sabendo na hora
status: review
plan: docs/specs/plan.md#29
baseline: 0d96ceb
---

## Intent
Quando a escrita de uma faixa falha (disco cheio, unidade removida, arquivo bloqueado), a gravação perde todo o áudio dali em
diante e nada avisa: o cronômetro e os medidores continuam. O usuário descobre só ao abrir a transcrição.

## Evidência (teste descartável sobre o baseline, 2026-12-24)
Com a escrita recusada a partir de um ponto do arquivo: o arquivo parou de crescer, o estado continuou `Recording`,
`MicStalled` falso e `LastError` vazio. O Stop terminou sem erro e a gravação foi salva como se estivesse completa.

Pela leitura do código:
- `ChunkWriter.WriteLoopAsync` termina na primeira exceção, e ninguém olha a tarefa até o `DisposeAsync`.
- `Put` segue enfileirando numa fila sem limite, então o áudio se acumula na memória do Host.
- No `DisposeAsync`, `await writing` lança antes de `file.DisposeAsync()`: o arquivo fica aberto.
- `RecordingCapture.StopAsync` engole a exceção sem registrar.
- A duração salva vem do relógio, não do áudio gravado.

## Code map
- `src/Witnix.Audio/ChunkWriter.cs:15,34,38-41,51-66,110-117`
- `src/Witnix.Audio/Capture.cs:92-99` (`TrackRecorder.DisposeAsync`) e `:187-190` (`catch (Exception) { }`)
- `src/Witnix.Host/RecordingSession.cs:236-242` (duração pelo relógio)
- `src/Witnix.Host/HostCore.cs:573-585` (`RefreshSilentWarning`: verificação de 1 s, onde entra o aviso)
- `src/Witnix.Contracts/HostApi.cs:224` (`HostState`) e `Ipc.cs:14` (versão do contrato)
- `src/Witnix.App/ViewModels/MainViewModel.cs:626` (faixa de aviso) e `Assets/i18n/en.json`, `pt-BR.json`

## Approach
1. Numa falha de E/S, o `ChunkWriter` guarda o bloco e tenta de novo a cada 2 s, sempre a partir de `44 + quadros × 2`, para
   um bloco escrito pela metade não deslocar o áudio.
2. A espera tem limite: 5 min de áudio por faixa (~19 MB). Passado o limite, a faixa é dada como perdida: o que chega depois é
   descartado e o arquivo fica válido até onde foi.
3. O estado sobe até o `HostState` num campo novo e vira aviso visível na faixa que já mostra `warning.mic_stalled`. O log
   registra o começo e o fim da falha, uma vez cada.
4. No Stop: última tentativa, arquivo sempre fechado (`finally`), exceção registrada e, se houve perda, duração tirada do áudio.

**Assumido, a confirmar com o autor:** a gravação continua com as faixas que ainda gravam; não para sozinha.

## Boundaries
- A callback de áudio continua sem tocar no disco e sem esperar por ninguém.
- Sem mudar o formato do WAV nem do metadata. O contrato IPC sobe uma versão.
- Fora: avisar de pouco espaço antes de gravar.

## Edge cases
| Caso | Esperado |
|---|---|
| A escrita volta em menos de 5 min | nenhum áudio perdido; o aviso some |
| Passa de 5 min | aviso permanece, memória estável, arquivo válido até a falha |
| Falha só na faixa do microfone | a do sistema segue; o aviso aparece |
| Falha ao atualizar o cabeçalho | mesmo tratamento; o arquivo continua legível |
| Stop durante a falha | salva o que há no disco, com a duração real, e avisa |
| Gravação pausada durante a falha | a pausa funciona; o aviso continua |
| Gravar uma parte continuada | idem |

## Acceptance
- O aviso aparece em até 5 s da primeira falha.
- A memória do Host não cresce sem limite enquanto a escrita falha.
- A duração salva corresponde ao áudio em disco.
- Há teste com escrita recusada (por exemplo, `FileStream.Lock` numa região à frente do fim do arquivo) que falha antes e passa depois.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%.
- À mão: gravar num disco virtual pequeno até encher; conferir o aviso nos dois idiomas.

## Implementation notes
- Retrying is per writer (`ChunkWriter(keepTrying: true)`, only the recording's tracks). `WavMixer` and other users keep
  failing on the first error, so a mix is never left cut short without an exception.
- `HostState.DiskWrite` (`Ok`, `Retrying`, `Lost`). After Stop, `Lost` stays with its own text (the last recording is
  incomplete) until the next Start; there is no button to dismiss it.
- The 5 min limit counts only while writing fails. A write that hangs without failing is not bounded.
- At Stop, a failing track is tried for up to 10 s more (every 200 ms), about 2 s when the Host is quitting; the tracks close
  in parallel, so the limit is for all of them. Only a dropped block of audio makes the track `Lost`, not a refused header.
- After 3 failures in a row the file is opened again (never created or truncated), for a drive that dropped and came back. A
  file that is gone, or shorter than what was written, counts as still failing.
- With audio lost, the duration is that of the longest track on disk; the minimum length still goes by the time recorded, so a
  disk that fails early does not get the recording deleted. When the disk also refuses the mix or `metadata.json`,
  the Stop fails with the tracks kept, and item 35 finishes the recording later: saved without the mix, it could lose a microphone.
- As assumed: the recording goes on with the tracks that still write.
- Line coverage of the changes was not measured. To check by hand: record on a small virtual disk until it fills; see the
  warnings in both languages, free space within 5 min once, and let it pass 5 min once.
