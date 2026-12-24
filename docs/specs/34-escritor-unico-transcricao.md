---
title: Correções na transcrição, nomes e perfis de voz não se perdem em gravações simultâneas
status: review
plan: docs/specs/plan.md#34
baseline: 0d96ceb
---

## Intent
`metadata.json` é alterado sob uma trava (item 1). `transcript.json`, `speaker_names.json` e `voice_profiles.json` não: duas
alterações ao mesmo tempo leem a mesma versão, e a última apaga a outra, ou uma delas falha.
O caso mais provável é corrigir uma frase ou um nome enquanto a transcrição daquela gravação termina.

## Evidência (testes descartáveis sobre o baseline, 2026-12-24)
- 50 pares de edições simultâneas em trechos diferentes de uma transcrição de 600: 12 pares perderam uma edição sem erro e 38
  tiveram exceção. Nenhum par terminou certo.
- 200 edições em paralelo: 14 ficaram.

Pela leitura do código:
- **Continuar uma reunião pode apagar correções.** O job lê a transcrição anterior (`JobRunner.cs:161`), transcreve por minutos e
  grava essa cópia (`:173`). O que o usuário corrigiu na parte antiga nesse meio-tempo se perde. A tela não bloqueia a edição.
- `VoiceProfileStore` não tem trava. `SaveSpeakerNames`, `DeleteVoiceProfile` e o fim de um job podem escrever juntos.
- "Substituir tudo" faz uma chamada por trecho: cada uma relê e regrava a transcrição inteira e recarrega a gravação na tela.

## Code map
- `src/Witnix.Host/HostCore.cs:639-668` (`SaveSpeakerNames`, `EditSegment`)
- `src/Witnix.Host/JobRunner.cs:158-174` (parte continuada), `:230-241` (falantes), `:248-264` (`ApplyVoices`)
- `src/Witnix.Host/RecordingStore.cs:17,89` (`Update`, `Exclusive`: a trava que já existe)
- `src/Witnix.Core/VoiceProfiles/VoiceProfileStore.cs:46-97`
- `src/Witnix.Core/IO/AtomicFile.cs` (exige que escritores do mesmo arquivo se revezem)
- `src/Witnix.App/ViewModels/RecordingViewModel.cs:865-882` (`ReplaceAllAsync`)

## Approach
1. `RecordingStore` ganha a alteração da transcrição e dos nomes: ler, alterar e gravar sob a mesma trava do metadata. Uma trava
   só, para não haver ordem entre travas. Todos os escritores do code map passam por ela.
2. Na parte continuada, dentro da trava, o job relê a transcrição atual e troca só os trechos a partir de `from`.
3. Trava em `VoiceProfileStore` em torno de cada ler-alterar-gravar.
4. Chamada nova para várias edições de uma vez, com uma gravação e um aviso. "Substituir tudo" passa a usá-la, e desfazer
   continua funcionando trecho a trecho. A versão do contrato sobe.

## Boundaries
- A trava nunca envolve chamada ao Worker nem espera longa.
- Sem mudar formatos de arquivo, que o TalkTrack em Python também lê.
- Um teste impede novos chamadores diretos de `SaveTranscript` e `WriteSpeakerNames` fora do `RecordingStore`.

## Edge cases
| Caso | Esperado |
|---|---|
| Duas edições em trechos diferentes ao mesmo tempo | as duas ficam |
| Duas edições no mesmo trecho | a última vale; `OriginalText` guarda o texto original |
| Correção na parte antiga enquanto a nova é transcrita | a correção fica |
| Correção num trecho durante a identificação de falantes | texto e falante ficam |
| Nome digitado no instante em que o job aplica os perfis | o nome digitado vale |
| Excluir um perfil enquanto um job termina | o perfil não volta |
| Gravação excluída no meio | nada é recriado |
| Substituir tudo com 500 ocorrências | uma gravação em disco; desfazer funciona |

## Acceptance
- Os dois testes da evidência passam sem perda e sem exceção.
- Há teste da correção na parte antiga durante a transcrição da nova. Se for preciso, separar essa etapa do `RunJobAsync` para
  testá-la sem o Worker.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- Cobertura das linhas alteradas em Core/Host ≥80%. Sem testes pesados de GPU.

## Implementation notes
- `RecordingStore` grava transcrição e nomes sob a mesma trava do metadata. Leituras que antecedem uma gravação usam `Load*` (arquivo preso é erro, não é vazio).
- `JobRunner.SaveText` e `JobRunner.SaveSpeakers` são as etapas extraídas, testadas sem Worker.
- `VoiceProfileStore` tem trava própria, sempre tomada por dentro da do `RecordingStore`, nunca o contrário.
- Contrato 23: `EditSegmentsAsync(dir, SegmentEdit[])`. Índice inválido não altera nada.
- "O nome digitado vale": vale o que o app envia. Se ele enviar o conjunto de nomes antigo logo após o job preencher os automáticos, os automáticos saem, como antes.
