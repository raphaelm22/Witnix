---
title: Escrita segura do metadata.json
status: review
plan: docs/specs/plan.md#1
baseline: 13682eb0ed82ae7b45a9b957ea832fe3e7c53516
---

## Intent
Hoje o nome e as tags postos durante a gravação são perdidos no Stop: `RecordingSession` regrava o metadata lido no início.
O mesmo aconteceria com a futura chave `folder`. Cada escritor passa a alterar só as suas chaves, sobre o que está em disco.

## Code map
- `src/Witnix.Host/RecordingSession.cs` (leitura no Start; regravações em FinishPart e Stop)
- `src/Witnix.Host/HostCore.cs` (Rename, SetTags, NameAfterMeeting, RecoverAsync, TryJoinPendingPartAsync/RecoverPart)
- `src/Witnix.Host/JobRunner.cs` (grava metadata no fim do job)
- `src/Witnix.Core/Recordings/` (RecordingFolder, RecordingMetadata), `src/Witnix.Core/IO/` (AtomicFile usa um `.tmp` fixo)
- Desenho: `docs/specs/redesign/tecnico.md`, D2

## Boundaries
- Um único ponto de ler-alterar-gravar no Host, com lock; todos os escritores de `metadata.json` passam por ele.
- Sem lock entre processos. App e MCP continuam só lendo. Sem mudança de formato, de UI ou de contrato IPC.
- Chaves desconhecidas do JSON são preservadas.

## Edge cases
| Caso | Esperado |
|---|---|
| Rename + SetTags + chave `folder` durante gravação nova, depois Stop | os três permanecem |
| Idem em gravação continuada | permanecem |
| Idem em continuação curta demais (parte descartada) | permanecem |
| Rename durante `RecoverAsync` (nova e continuada) | permanece |
| Recuperação de parte pendente (`RecoverPart`) | permanece |
| NameFromMeeting ligado e nome digitado durante a gravação | o título da reunião não substitui |
| Escritas simultâneas no mesmo diretório | nenhuma se perde, sem erro no `.tmp` |
| Leitor com o arquivo aberto na hora da troca | a escrita conclui (repetir o move) e leitura falha não é tratada como "gravação apagada" |

## Acceptance
- Nome e tags dados durante a gravação continuam após o Stop, também numa gravação continuada e durante a transcrição.
- Há teste que falha antes da correção e passa depois.

## Verification
- `dotnet build Witnix.slnx -c Release`
- `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80% (registrar também a linha de base total); spike do Stryker nos arquivos alterados.
- Não rodar testes pesados de transcrição/diarização (GPU compartilhada).

## Implementation notes
- Ponto único: `src/Witnix.Host/RecordingStore.cs` (`Update` = lock, reler, alterar, gravar; `Delete` sob o mesmo lock, para uma atualização não recriar o arquivo apagado). `RecordingSession` mantém o metadata do Start só para offset/contagem da parte e como `fallback` se o arquivo sumir ou estiver corrompido.
- `RecordingSession.FinishPart` deixou de receber o metadata: lê do disco (testes existentes ajustados).
- Não lido ≠ ausente: `RecordingFolder.LoadMetadata` lança; `ReadMetadata` segue devolvendo null. Retry de ~0,9 s (`Core/IO/Retry.cs`) no `Move` do `AtomicFile` e, só a pedido, na leitura: a tolerante (`TryRead`, `ReadMetadata`, `ReadTranscript` etc.) faz uma tentativa (thread da UI); o Host pede `retry: true` ou usa `LoadMetadata` antes de gravar.
- Surpresa (fora do code map): quem tratava "não li" como "gravação apagada" também era o App (`RecordingItem.Refresh`); corrigido lá, sem mudança de UI. Limite: num `ReloadRecordings` completo, um arquivo preso no momento da leitura (tentativa única) fica fora da lista até a próxima recarga.
- Costura para teste: `HostCore.CaptureSources` (fontes de áudio falsas; mesmo padrão de `AppOnMicrophone`).
- `JobRunner` passa a falhar o job se o metadata estiver preso no início (antes refaria a transcrição inteira por cima das correções) e só limpa `transcribe_from` se o job o leu.
- Red: 11 testes falharam contra o código original pelo motivo esperado. Green: `dotnet build` sem avisos; 411 testes, 390 ok, 0 falhas, 21 ignorados (dependem de variáveis de ambiente/GPU/dispositivo). Host.Tests repetido 6x sem falha.
- Cobertura, medida antes das correções das revisões (`dotnet-coverage` 18.12 em tool-path temporário): linhas alteradas em Core/Host 87,6% (78/89). Total Core 96,5% → 96,3%; Host 27,8% → 40,5%. Sem cobertura: `JobRunner` (2 linhas, exigem Worker/GPU) e a criação dos dispositivos reais em `RecordingSession.Devices`.
- Stryker 5.2 (`--test-runner mtp`, preview) funcionou numa cópia do repo. Score: Core (AtomicFile, JsonFile, Retry) 36,7%; Host (RecordingStore, RecordingSession) 31,3%. Sobreviventes: sobretudo logs, escolha de dispositivos reais, limites/backoff do Retry e `SplitLastPart` de gravação nova pausada (sem teste de pausa, anterior a esta mudança).
- Revisão: `FinishPart` usa como `fallback` só o recebido e devolve se gravou; gravação excluída durante a junção não volta nem é enfileirada (idem na recuperação de gravação nova).
- Adiado: o lock do `RecordingStore` é global e estático, com o sleep do retry dentro; passar a lock por diretório no futuro.
- Limite (comportamento anterior): parar uma gravação nova com o metadata preso por mais de ~0,9 s ainda devolve erro; ela é recuperada no próximo início.
- App, não lido ≠ ausente no que volta ao Host inteiro (`RecordingViewModel`): nome, tags, nomes de falantes e notas não são substituídos na tela por um arquivo preso, e nada é enviado sem o que está em disco; o rename só vai quando o usuário mudou o nome. Transcript preso mantém a conversa. Settings vêm do Host, não do disco.
- Adiado (anterior à mudança): `VoiceProfileStore.Load` com arquivo preso faz `BackupCorrupt` e perde os perfis.
- Adiado: `JobRunner`/`SaveTranscript` sobrescrevem speaker names e matches se estiverem presos.
- Adiado: `fallback` no `BeginPart` da continuação.
- Adiado: mensagem "the part is kept" do Stop de continuação.
- Adiado: teste de rename durante a transcrição e cobertura do `JobRunner`.
- Limitação: nome de falante digitado enquanto `speaker_names.json` está preso não é salvo. Correção futura: o Host mescla só o nome alterado.
