---
title: Transcrição leve (TinyASR) para computador sem GPU, com escolha guiada
type: feature
status: ready
risk: medium
created: 2026-12-30
baseline: 30ff6cb
plan: docs/specs/plan.md#44
---

## Architecture
- `docs/arquitetura/README.md`: ADR-08 e ADR-16 (motores de hoje); esta spec cria o ADR-21 (motor leve).

## Intent
**Problem:** sem GPU, o Whisper leva de 6 a 18 min por hora de reunião (medido em dois notebooks), e quem quer velocidade só tem o
Whisper small, que erra mais. A tela pede para escolher entre dez modelos e quatro dispositivos, sem dizer o que serve ao computador.
**Approach:** um segundo motor, leve, na CPU. O usuário escolhe entre **Automático**, **Melhor qualidade** e **Leve**. O recomendado
muda com o computador e já vem marcado; sair dele é permitido, com a consequência escrita e a volta a um clique.

**Evidência** (5 min de cada uma de 14 reuniões do usuário; o árbitro é o Parakeet, não há transcrição humana):

| | Difere do árbitro | Trechos perdidos | Termos em inglês | Velocidade na CPU |
|---|---|---|---|---|
| Whisper turbo | 16,7% | 2 | 71 | 10x |
| TinyASR | 16,9% | 11 | 28 | 75x |
| Whisper small (6 reuniões; TinyASR nas mesmas: 17,5%) | 24,6% | — | — | 9 a 10x |

Os termos são 11, escolhidos entre os que o TinyASR errava: a diferença média é menor. A média geral empata, mas ele perde trechos e jargão. Por isso ele nunca é o recomendado onde há GPU.

## Boundaries
**Always**
- "Tem GPU" = o Witnix consegue rodar o Whisper nela: NVIDIA (ADR-16) ou Intel (ADR-08). AMD, NVIDIA antiga e "Processar em: CPU"
  contam como sem GPU.
- Automático: com GPU, Whisper; sem GPU, Leve.
- Atualizar o app não troca o motor de ninguém. Sem a chave nova em `settings.json`, vale "Melhor qualidade"; só uma instalação nova
  (sem `settings.json`) começa em Automático. Quem já usa sem GPU vê a sugestão nas configurações e decide.
- O motor leve recebe os lotes do VAD do Witnix (`WhisperTranscriber`), não o modo arquivo do TinyASR, que perde fala após pausas
  (issue 107) e foi pior nas medições (18,0%).
- Biblioteca compilada por nós de um commit fixo; modelos com revisão e SHA-256 fixos.

**Never**
- Bloquear ou esconder uma escolha, ou trocar para Leve porque a GPU falhou: a falha segue indo para o Whisper na CPU.
- macOS nesta entrega: toda GPU da Apple roda o Whisper, e a opção não aparece lá.
- Publicar versão com o TinyASR antes de 2027-01-12: a licença Apache 2.0 é de 2026-12-29 (antes era GPL-v3) e o projeto só adota
  versões com duas semanas.

## Tela: Configurações > Transcrição
Grupo **Qualidade**, o primeiro da página, com três opções de rádio. A etiqueta "Recomendado" fica na opção certa para o computador.

| Opção | Texto |
|---|---|
| Automático | "Neste computador: melhor qualidade, na {GPU}." ou "Neste computador: leve, porque não há GPU que o Witnix use." |
| Melhor qualidade (Whisper) | "Erra menos, principalmente termos em inglês. Fica melhor com uma GPU." |
| Leve (TinyASR) | "Pronto em poucos minutos sem GPU, com um download de {tamanho}. Erra mais termos em inglês e pode perder trechos curtos." |

Aviso abaixo das opções, só fora do recomendado, com o botão **Usar o recomendado**:
- Leve com GPU: "Este computador tem uma GPU ({GPU}). A melhor qualidade roda nela e erra menos."
- Melhor qualidade sem GPU: "Sem GPU, o texto pode levar de 6 a 18 minutos por hora de reunião."
- Whisper tiny, base ou small, com idioma português e sem GPU: "O modo Leve é mais rápido e erra menos que este modelo."
- O mesmo modelo com GPU, também em Automático: "O modelo {modelo} erra mais em português. O recomendado é o Large v3 turbo."

"Usar o recomendado" volta para Automático e, se o aviso era do modelo, também para o Large v3 turbo.

"Modelo do Whisper" e "Processar em" vão para **Avançado**, recolhido. O modelo fica desabilitado quando o Whisper não é usado.

## Edge cases
| Scenario | Expected |
|---|---|
| Idioma em "Detectar" | O `tinylid` escolhe entre pt, en, es, it, fr e de com o primeiro minuto de áudio com fala; um idioma por gravação |
| Detecção com pouca certeza (abaixo de 0,6) | Tenta mais dois trechos de um minuto; se nenhum passar, a gravação é feita com o Whisper e o log diz por quê |
| Modelo Whisper só de inglês (`.en`) escolhido | Leve o ignora e usa o idioma escolhido |
| GPU ainda não identificada ao abrir a tela | A tela abre na hora; etiqueta e aviso aparecem quando a resposta chega |
| Download do modelo leve falha | Mesmo tratamento do Whisper: retoma, confere o hash e mostra o erro |
| Biblioteca não carrega (CPU antiga, antivírus) | O job segue no Whisper e o aviso do job diz isso |
| Biblioteca derruba o Worker no meio da transcrição | A segunda tentativa é com o Whisper, no dispositivo escolhido, e o aviso do job diz isso |
| Ao vivo, idioma sem certeza depois dos três trechos | O ao vivo passa para o Whisper; se o modelo não foi baixado, o job faz tudo depois |
| "Processar em: GPU Intel" num computador só com NVIDIA | Conta como sem GPU: é na CPU que o Whisper rodaria |
| Melhor qualidade pedida numa reunião continuada com texto ao vivo pendente | O texto ao vivo é descartado e a reunião é refeita do começo |
| Melhor qualidade com tiny, base ou small configurado | Usa o Large v3 turbo; o tamanho anunciado é o dele |
| Gravação sendo transcrita agora | O item de melhor qualidade fica desabilitado; o pedido não é gravado |
| Reunião importante feita no Leve | Menu "Transcrever de novo com melhor qualidade", com o tamanho do download se faltar o modelo |

## Decisões técnicas
- **Biblioteca.** `dkaraush/tinyasr`, commit `c2e03f26442ab2e4b9e14c3919a85eede2f86d84`, obtido por `git fetch` desse commit. Rust 1.101.0:
  `cargo rustc --release --features c-api --crate-type cdylib`. Sai em `third_party/tinyasr/` (fora do git, como o OpenVINO) e vai para
  `tinyasr\` ao lado do app. `pack.ps1` chama o script; o `ci.yml` também, antes dos testes, para as chamadas nativas serem testadas.
- **Modelos.** Hugging Face `TelegramMessenger/TinyASR`, revisão `0b8ad96c026b90e3d47e20fa2b3d7b0c87a68239`, arquivos `.gz` (o hash é o do
  `.gz`; guarda-se o arquivo aberto, em `~/.witnix/models/tinyasr/`):

  | Arquivo | Bytes | SHA-256 |
  |---|---|---|
  | `models/en-es-it-pt.tzf.gz` | 32201841 | `7f2dcfcf16abd076769291aff538afa48ae08697c1ec69b90c7b9896f28b2e20` |
  | `models/fr-de.tzf.gz` | 32274593 | `bad824503ae2250abab9004e36e863746e540209e01200a2294314e185a6b226` |
  | `models/tinylid.bin.gz` | 3877996 | `40237963d6012b31ac8a62a3efe887f0a1a1a07ed6dd99bf0b3e48b739029876` |

  A biblioteca não lê o `silero_vad_v6.onnx` do app (export do faster-whisper): exige o `silero_vad.onnx` do Silero, que vai no app
  como `silero_vad_tinyasr.onnx` (o `models/silero_vad.onnx.gz` da mesma revisão, aberto; 2,2 MB, MIT).
- **Quem decide o motor.** Uma regra pura no Core, `Resolve(escolha, temGpu, idioma)`, usada pelo Worker, que é quem conhece as GPUs. Idioma
  fora dos seis, escrito à mão nas configurações, também dá Whisper. O Worker devolve ao Host o motor usado.
- **Refazer com melhor qualidade.** `EnqueueAsync(dir, bestQuality)` marca o pedido no metadata da gravação, e o job usa o Whisper. A
  marca sai quando o job sai da fila: no fim, no cancelamento ou na falha. Assim o pedido sobrevive à queda do Host.
- **Metadata.** `transcribed_with`: `whisper` ou `light`. Sem a chave, é Whisper.

## Code map
- `src/Witnix.Inference/Transcription/IWhisperEngine.cs`: o motor leve entra aqui; `WhisperTranscriber` fica como está.
- `src/Witnix.Worker/InferenceEngine.cs`: `Whisper(model)` guarda um transcritor por modelo; `ResolveDevice` não diz se há GPU Intel.
- `src/Witnix.Worker/Models/ModelStore.cs`: downloads com hash. `src/Witnix.Host/ModelsAndDiagnostics.cs`: já lista as GPUs.
- `src/Witnix.App/ViewModels/SettingsViewModel.cs`, `SetupViewModel.cs`, `Views/SettingsWindow.axaml`.

## Tasks
- [ ] `build/build-tinyasr.ps1`, `.github/workflows/*.yml`, `Witnix.Inference.csproj`: compilar a DLL (1,2 MB, `c-api`) do commit fixo e levá-la no instalador
- [ ] `src/Witnix.Inference/Tiny/TinyAsr.cs`, `TinyLid.cs`: `IWhisperEngine` pela C API (`Device` = "CPU", até 4 threads) e detecção de idioma
- [ ] `src/Witnix.Core/Settings/AppSettings.cs`: `Transcription.Engine` (`auto`, `whisper`, `light`) e a regra pura de resolução, com testes
- [ ] `src/Witnix.Contracts/WorkerApi.cs`, `HostApi.cs`, `Ipc.cs`: motor nos pedidos, GPU utilizável para a tela; subir `ContractVersion`
- [ ] `ModelStore.cs`: pacotes `en-es-it-pt` (32 MB), `fr-de` (32 MB) e `tinylid` (4 MB); `Status` e `Ensure` por motor
- [ ] `InferenceEngine.cs`, `JobRunner.cs`: usar o motor resolvido e gravar no metadata qual foi usado
- [ ] `SettingsViewModel.cs`, `SettingsWindow.axaml`, `en.json`, `pt-BR.json`: grupo Qualidade, etiqueta, avisos, Avançado
- [ ] `SetupViewModel.cs`: o passo Modelos diz o que foi escolhido, por quê e o tamanho
- [ ] `RecordingViewModel.cs`: "Transcrever de novo com melhor qualidade", só em texto feito no Leve
- [ ] `docs/arquitetura/README.md` (ADR-21), `README.md`, `THIRD-PARTY-NOTICES.md` (Apache 2.0; dados YODAS, CC BY 3.0)

## Acceptance criteria
- AC1: Given instalação nova sem GPU, when o guia chega em Modelos, then o motor é o Leve e o download da transcrição é de até 70 MB.
- AC2: Given instalação nova com GPU NVIDIA ou Intel, when a primeira gravação é transcrita, then o Whisper é usado, como hoje.
- AC3: Given um `settings.json` da versão anterior, when o app é atualizado, then o motor e o modelo não mudam, com ou sem GPU.
- AC4: Given GPU e Leve escolhido, when a tela mostra o aviso e clico em "Usar o recomendado", then volta para Automático e o aviso some.
- AC5: Given Automático sem GPU, when transcrevo 1 h de reunião, then o texto sai em até 2 min neste computador, sem usar a GPU.
- AC6: Given o motor leve, when rodo as 14 reuniões do teste, then a diferença para o Parakeet fica em até 18%.
- AC7: Given a biblioteca ausente, when transcrevo, then o texto sai pelo Whisper e o usuário é avisado.

## Verification
- `dotnet build Witnix.slnx -c Release` · `dotnet test --solution Witnix.slnx -c Release --no-build` · `dotnet build Witnix.slnx -c Release -p:WitnixPlatform=Mac`
- NativeAOT publicado: os quatro casos (com/sem GPU × dentro/fora do recomendado), nos dois temas e idiomas, a 960x600.
- `tinylid` nas reuniões do usuário: português em 70 de 70 trechos de um minuto; certeza mediana 0,96, 5% abaixo de 0,92, mínimo 0,47.
- A medir: `tinylid` nos outros idiomas e a DLL num computador com antivírus corporativo.
