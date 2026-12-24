---
title: Dividir o HostCore por responsabilidade, sem mudar comportamento
status: review
plan: docs/specs/plan.md#40
baseline: 0d96ceb
---

## Intent
`HostCore` tem 1.852 linhas em quatro arquivos e responde por gravação, detecção de reunião, busca, notas, nomes, perfis,
modelos, diagnóstico, pastas, exclusão, prompts e recuperação. Os arquivos parciais separam o texto, não o estado: qualquer
método alcança qualquer trava. Isso dificulta ver qual trava protege o quê, e os itens 28, 34 e 35 nasceram dessa mistura.

## Code map (linhas do baseline)
| Peça sugerida | Hoje em `src/Witnix.Host` |
|---|---|
| Estado e avisos (`HostState`, `Update`, eventos) | `HostCore.cs:38-140` |
| Gravação (iniciar, parar, pausar, ao vivo) | `HostCore.cs:167-315`, `549-585` |
| Detecção de reunião | `HostCore.cs:316-530` |
| Biblioteca (busca, nomes, edições, notas, título, tags) | `HostCore.cs:587-709`, `881-935` |
| Modelos e diagnóstico | `HostCore.cs:711-880` |
| Pastas, exclusão e áudio | `HostCore.cs:938-1170`, `HostCore.Folders.cs`, `HostCore.Audio.cs` |
| Presença do app | `HostCore.cs:1180-1200` |
| Recuperação | `HostCore.cs:1202-1303` |
| Prompts | `HostCore.Prompts.cs` |

## Approach
1. Uma peça por PR, da mais isolada para a mais ligada: presença do app, modelos e diagnóstico, recuperação, prompts, detecção de
   reunião, biblioteca, pastas e, por fim, gravação.
2. Cada peça é dona do seu estado e da sua trava. O que precisa de outra recebe no construtor. `HostCore` fica como montagem e repasse,
   e `HostService` não muda.
3. Antes de mover, anotar no cabeçalho de cada classe o que a trava dela protege e em que ordem as travas podem ser tomadas.

## Boundaries
- **Nenhuma mudança de comportamento, contrato, formato ou log.** Defeito encontrado no caminho vira item próprio.
- Depois dos itens 28, 31, 32, 34, 35 e 37, para não mover código que está sendo corrigido.
- Sem contêiner de injeção e sem interface com uma implementação só.
- Os pontos de teste atuais (`CaptureSources`, `RelaunchUi`, `PartRetryDelays`, `RecycleBin`, `JobRunner.Job`) continuam acessíveis.
- Fora: `MainViewModel` (2.613 linhas com os parciais). Merece a mesma análise depois deste item.

## Edge cases
| Caso | Esperado |
|---|---|
| Operação que hoje toma duas travas | mesma ordem, agora escrita no cabeçalho |
| Evento disparado dentro de uma trava | continua como está, com teste, ou vira item próprio |
| Inicialização e encerramento | mesma sequência de `Program.cs` |

## Acceptance
- Em cada PR, os testes existentes passam sem mudar o que verificam (só construção e nomes).
- Ao fim, `HostCore` tem menos de 300 linhas e nenhuma peça passa de 500.
- O documento de arquitetura mostra as peças (item 41).

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`
- `pwsh build/pack.ps1 -Step publish` e um uso curto: gravar, pausar, parar, transcrever e buscar.

## Implementation notes
| Classe (`src/Witnix.Host/<classe>.cs`) | Responsabilidade | Trava | Linhas |
|---|---|---|---|
| `HostCore` | Montagem e repasse; carga e gravação das configurações; eventos | nenhuma própria (cria `recordingGate`) | 224 |
| `HostStateStore` | `HostState`: mudar e publicar em ordem | `gate` | 56 |
| `AppPresence` | Conexões do app, relançamento, abrir na bandeja | `uiRelaunches` | 47 |
| `ModelsAndDiagnostics` | Token, modelos, teste de áudio, status do sistema | `ModelsGate` | 198 |
| `RecordingRecovery` | Gravações abertas e partes descartadas | `recordingGate` (recebida) | 179 |
| `MeetingPrompts` | Prompts sobre a reunião | `promptsGate`, `promptTurn` | 224 |
| `MeetingDetection` | Início, fim, troca e nome da reunião | nenhuma | 245 |
| `MeetingMicrophoneLink` | Microfone que segue o do Teams | nenhuma | 51 |
| `RecordingLibrary` | Busca, nomes, edições, notas, título, tags, perfis de voz, "eu" | `notesGate` | 216 |
| `FolderOrganizer` | Criar, renomear, mover e remover pastas | nenhuma (a do `RecordingStore`) | 326 |
| `FolderRemoval` | Apagar a pasta do disco, agora ou depois (estática) | `removing` | 141 |
| `RecordingDeletion` | Excluir gravação ou só o áudio; fila de transcrição | `deletingAudio` | 227 |
| `Recorder` | Iniciar, pausar, mutar, parar, descartar, encerrar | `recordingGate` (recebida), `closingGate` | 260 |
| `LiveRuns` | Transcrições ao vivo | `live` | 90 |
| `PendingStops` | Paradas que falharam, tentadas de novo | `recordingGate` (recebida) | 85 |

- Ordem entre peças: `recordingGate` → `deletingAudio` ou `live` → estado → fila; `promptsGate` → estado. `FolderRemoval.removing`
  → `RecordingStore` → perfis de voz.
- `closingTracks`/`quitting` saíram da trava do estado para `closingGate`: os dois usos só se excluíam entre si.
- Além das peças do plano: `HostStateStore`, `LiveRuns`, `PendingStops`, `FolderRemoval` e `MeetingMicrophoneLink`, para o
  limite de 500 linhas e cada trava ter um dono.
- Ligações em ciclo (detecção, gravação, paradas pendentes) são delegados montados no construtor do `HostCore`.
- Nenhum teste mudou. `RecordingSession` passou a chamar `FolderRemoval` direto.
- Defeito anterior, não corrigido: `PromptTests.The_log_of_a_failure_has_no_text_of_the_meeting` falhou uma vez na suíte inteira.
  `HostLog` é global e `HostResilienceTests` e `RecoveryTests` chamam `HostLog.Init` fora da coleção `HostLog`.
- Não verificado: solução inteira e testes do app, publish NativeAOT, uso real, execução no macOS (só compilado).
