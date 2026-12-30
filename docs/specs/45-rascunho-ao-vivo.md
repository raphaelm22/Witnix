---
title: Rascunho ao vivo, refeito com melhor qualidade depois da reunião
type: feature
status: ready
risk: medium
created: 2026-12-30
baseline: ""
plan: docs/specs/plan.md#45
---

## Architecture
- `docs/arquitetura/README.md`: ADR-08 (transcrição ao vivo) e ADR-21 (motor leve, criado no item 44).

## Intent
**Problem:** a transcrição ao vivo de hoje segura a GPU e os modelos a reunião inteira, e o texto dela é o que fica, com 6,9% de
palavras diferentes de uma transcrição do arquivo inteiro (README). Quem acompanha ao vivo paga com qualidade.
**Approach:** durante a chamada, o motor leve mostra um **rascunho** pela CPU. Depois de parar, vale a escolha de Qualidade do item 44:
se for o Whisper (o recomendado com GPU), o rascunho é descartado e o texto é refeito do zero; se for Leve, o rascunho é o texto.

| Texto final | Ao vivo: rascunho leve (recomendado) | Ao vivo: Whisper |
|---|---|---|
| Whisper (com GPU) | **Descartado e refeito do zero** | Vira o texto final, como hoje |
| Leve (sem GPU) | Vira o texto final; falta só o trecho do fim | Não oferecido |

**Evidência:** cortar a fala a cada 20 s quase não custa qualidade (17,3% de diferença para o árbitro, contra 16,9% com lotes de até 60 s);
a cada 10 s já custa (18,3%). O gasto é de cerca de 5% de um núcleo da CPU.

## Boundaries
**Always**
- O rascunho só some depois que o texto final está salvo no disco.
- O rascunho aparece com o nome "Rascunho", na tela e no MCP. Ele não é editável.
- Prompt pós-reunião (item 21), falantes e perfis de voz usam só o texto final.
- O rascunho não usa a GPU nem espera por ela: um job da reunião anterior corre ao mesmo tempo.
- Continua ligado por reunião, pelo botão ou pelo MCP, como hoje.

**Never**
- Misturar no texto final trechos do rascunho com trechos do Whisper.
- Ligar o rascunho sozinho em toda gravação, ou mostrar palavra por palavra: ficam para depois de medir o uso real.

## Tela
Configurações > Transcrição, grupo **Durante a reunião**, logo abaixo de Qualidade:

| Opção | Texto |
|---|---|
| Rascunho leve · Recomendado | Final no Whisper: "Quase não usa o computador. Depois de parar, é descartado e refeito com melhor qualidade." Final no Leve: "Quase não usa o computador. O texto fica pronto segundos depois de parar." |
| Whisper ao vivo | "Usa a GPU a reunião toda. O texto fica pronto segundos depois de parar, mas erra um pouco mais que o refeito." |

- Com o final no Leve, "Whisper ao vivo" aparece desabilitado: "Disponível com Melhor qualidade".
- "Transcrever agora" ganha a mesma explicação da opção em uso, no lugar da atual (`live.start_hint`).
- Durante a gravação: "Rascunho" ao lado do título. Depois de parar: "Rascunho. A versão final está sendo feita."

## Edge cases
| Scenario | Expected |
|---|---|
| A transcrição final falha ou é cancelada | O rascunho é salvo como texto, marcado "Rascunho", com o botão "Refazer com melhor qualidade" |
| "Transcrever ao parar" desligado, ou gravação abaixo da duração mínima | Igual: o rascunho é salvo e marcado (hoje o texto ao vivo se perde) |
| GPU falha no meio do texto final | O Whisper segue na CPU, como hoje; o rascunho continua na tela |
| Modelo leve ainda não baixado ao clicar em "Transcrever agora" | Baixa na hora (32 MB), com progresso; o rascunho alcança a reunião desde o começo |
| Idioma em "Detectar" | O rascunho começa no último idioma detectado (o do app na primeira vez). O `tinylid` confere com 5, 10 e 20 s de fala; com certeza de 0,6 ou mais em outro idioma, o rascunho troca e é refeito do começo |
| Reunião que mistura idiomas | Um idioma por rascunho; com o final no Whisper, o texto final não herda isso |
| Rascunho falha no meio da reunião | A gravação não é afetada; o texto final sai depois de parar |
| Reunião continuada | Só a parte nova é refeita; a anterior fica com as correções |
| Opções mudadas durante a gravação | Valem na próxima vez que a transcrição ao vivo for ligada |
| App ou computador cai antes do texto final | A recuperação de hoje transcreve do zero; o rascunho não volta |

## Code map
- `src/Witnix.Host/LiveRuns.cs`, `LiveTranscription.cs`: ligam e guardam o texto ao vivo, só em memória.
- `src/Witnix.Host/JobRunner.cs`: `AddLiveResultAsync` é onde o texto ao vivo entra no final. É aqui que o rascunho é descartado.
- `src/Witnix.Host/Recorder.cs:159`: sem transcrição automática, nada recolhe o texto ao vivo.
- `src/Witnix.Inference/Transcription/LiveStep.cs`: hoje espera 30 s de fala, 3 s de silêncio e trechos de até 60 s.
- `src/Witnix.App/ViewModels/MainViewModel.cs:596`: a tela já mantém o texto ao vivo até o final chegar.

## Tasks
- [ ] `AppSettings.cs`: `Transcription.LiveEngine` (`light` por padrão, `whisper`) e a regra pura "o texto ao vivo fica ou é descartado", com testes para as quatro combinações
- [ ] `LiveStep.cs`: limites por motor; no leve, lotes a partir de 5 s e trechos de até 20 s
- [ ] `InferenceEngine.cs`, `WorkerApi.cs`: o passo ao vivo no motor pedido, fora da fila da GPU
- [ ] `LiveRuns.cs`, `LiveTranscription.cs`: lembrar o motor de cada execução, baixar o modelo leve se faltar, trocar de idioma refazendo o rascunho
- [ ] `JobRunner.cs`: não somar o rascunho ao texto final; salvá-lo, marcado, se o job falhar ou for cancelado
- [ ] `Recorder.cs`, `RecordingMetadata.cs`: salvar o rascunho marcado quando não há job; a marca sai quando o final é salvo
- [ ] `LiveSession.cs`, `RecordingViewModel.cs`, `SettingsViewModel.cs`, `Views/*.axaml`, `en.json`, `pt-BR.json`: opções, "Rascunho", botão de refazer
- [ ] `src/Witnix.Mcp/RecordingTools.cs`, `RecordingLibrary.cs`: dizer que o texto é um rascunho e que o final virá
- [ ] `README.md`, `docs/arquitetura/README.md`: transcrição ao vivo

## Acceptance criteria
- AC1: Given GPU e as opções recomendadas, when paro uma gravação com rascunho, then o Whisper transcreve a gravação desde o começo e nenhum trecho do rascunho entra no texto final.
- AC2: Given o rascunho ligado, when a reunião corre, then o Worker não carrega o Whisper nem usa a GPU.
- AC3: Given fala contínua, when o rascunho está ligado, then cada trecho aparece em até 35 s (hoje, até cerca de 75 s).
- AC4: Given o texto final em andamento, when abro a gravação, then vejo o rascunho com o aviso até o final substituí-lo.
- AC5: Given que o job final falha ou é cancelado, when reabro o app, then o rascunho está lá, marcado, e "Refazer" o troca pelo final.
- AC6: Given sem GPU em Automático, when paro 1 h de reunião com rascunho, then o texto fica pronto em até 15 s, antes dos falantes.
- AC7: Given "Whisper ao vivo", when paro a gravação, then o comportamento é o de hoje.
- AC8: Given um prompt pós-reunião em "Sempre", when só há rascunho, then ele não roda.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build`, com casos novos em `LiveEndToEndTests` e `WorkerJobTests`.
- À mão, numa reunião real: rascunho por 30 min com GPU; conferir uso da GPU em zero, CPU e memória do Worker antes e depois.
