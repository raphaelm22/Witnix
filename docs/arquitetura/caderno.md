# Caderno · TalkTrack .NET

Fase atual: 6 · Porte: solução · Vistas: C4 1 e 2 + pipeline de processamento + estrutura da solution · Atualizado: 2026-10-23
Pasta do documento: D:\tools\talktrack-dotnet\docs\arquitetura · Artefato publicado: https://claude.ai/artifact/YRExfgKweKt4rdk7nj9MU9 (v1, 2026-10-23)
Fonte de origem: PoC em D:\tools\talktrack-dotnet-poc (README.md) · Revisão (fase 5): 2026-10-23 (subagente; achados tratados abaixo)
Código Python de referência: D:\tools\TalkTrack, branch local/uso 089c5e8 (caminhos abaixo relativos a ele, salvo "PoC")

## Enquadramento
- Problema em uma frase (proposta, a confirmar): o TalkTrack é um app Python de 2 GB de runtime, numa stack que o autor do port não domina; queremos um app .NET equivalente, público, que grave, transcreva e identifique quem falou em reuniões com a mesma qualidade, menos espera após o Stop e instalação mais leve, lendo as gravações, configurações e perfis de voz do TalkTrack atual.
- Resultado esperado: app .NET publicado no GitHub, instalável por terceiros, que lê os dados do TalkTrack atual.
- Escopo: captura, transcrição ao vivo e pós-Stop, diarização, perfis de voz, UI de gravações/transcrição, resumos de IA, empacotamento e distribuição.
- Fora de escopo: mudar os modelos (Whisper large-v3-turbo, pyannote community-1).
- Quem aprova / quem precisa saber: o usuário (autor do port). Mantenedor do TalkTrack original precisa saber (crédito, MIT).
- Prazo ou marco que restringe: nenhum informado.
- Público: projeto público; instalador, notices de licença e fallback sem GPU Intel importam desde a v1.

## Fatos (o que existe hoje)
### PoC
| Id | Fato | Evidência | Conferido em |
|---|---|---|---|
| F-02 | PoC .NET atinge paridade: WER 0–0,1% vs Python, 99,1–99,7% de concordância de diarização, mesmos scores de perfil de voz | PoC `README.md:8-22` | 2026-10-23 |
| F-03 | Diarização .NET 1,7–2x mais rápida (segmentação CPU + embeddings OpenVINO GPU em pipeline); transcrição igual (mesmo motor) | PoC `README.md:10-22` | 2026-10-23 |
| F-04 | Transcrição .NET usa a C API do OpenVINO GenAI via P/Invoke; o wheel pip não traz a C API, só o arquivo de release Windows | PoC `src/AsrOv/OvWhisper.cs:79-108`, `README.md:55-56` | 2026-10-23 |
| F-05 | Embedder exportado dos pesos gated do pyannote não pode ser redistribuído; WeSpeaker voxceleb_resnet34_LM público (CC-BY-4.0) tem pesos idênticos (cos 1,0) | PoC `README.md:48-52` | 2026-10-23 |
| F-06 | AHC simples sem VBx erra o número de falantes em 2 de 3 reuniões | PoC `README.md:43-44` | 2026-10-23 |
| F-07 | Whisper.net/Vulkan 1,4–1,7x mais lento; sherpa-onnx 70% de acerto, só CPU | PoC `README.md:40-42` | 2026-10-23 |
| F-08 | Runtime Python 2,0 GB (torch 518 MB); runtimes .NET da PoC ~350 MB sem trimming; modelos ~820 MB nos dois | PoC `README.md:57-58` | 2026-10-23 |
| F-45 | Whisper na CPU, reunião de 15,2 min: OpenVINO GenAI CPU 265 s (carga 4,4 s), faster-whisper int8 CPU 700 s (carga 14,9 s), OpenVINO GPU 129 s; diferença de texto contra a GPU: 4,1% (OV CPU) e 12,6% (faster-whisper CPU) | PoC `out-ov/cpu-ov.log`, `out-ov/recording_20261016_151340.{net-ovgenai,net-ovgenai-cpu,fw-cpu}.json` | 2026-10-23 |
| F-46 | Embedder montado do WeSpeaker público (trunk até layer4 + pooling ponderado do pyannote + seg_1, sem o `- mean_vec` do modelo público) é numericamente igual ao exportado dos pesos gated (cos 1,0, dif. máx. 4,5e-7) e reproduz a diarização nas 3 reuniões: acerto 90,4/85,6/87,7%, concordância com o Python 99,5/99,7/99,2%, scores de perfil iguais | PoC `tools/build_public_embedder.py`, `out-pub/` | 2026-10-23 |
| F-47 | Intel.ML.OnnxRuntime.OpenVino 1.24.1 traz openvino.dll 2025.4.1; o GenAI usa 2026.4.1, mesmo nome de DLL: não convivem no processo do Worker | ProductVersion dos dois openvino.dll | 2026-10-23 |
| F-48 | Embedder pela C API do OpenVINO 2026.4.1 (lê o ONNX direto) na GPU: diarização da reunião de 15 min em 31,5 s (Release), mesmos 5 falantes, ≥ 99% de concordância com a PoC | `tests/Witnix.Inference.Tests/RealMeetingTests.cs` | 2026-10-23 |
| F-30 | PoC não cobre UI, captura, transcrição ao vivo nem IA | PoC `README.md:59-60` | 2026-10-23 |

### App Python: tamanho, stack, licença
| Id | Fato | Evidência | Conferido em |
|---|---|---|---|
| F-01 | ~14,4 mil linhas em app/, ~8 mil de UI; main_window.py 1861 linhas | `wc -l app/**/*.py` | 089c5e8 |
| F-09 | TalkTrack é MIT, copyright ObscureAintSecure | `LICENSE:1-3` | 089c5e8 |
| F-10 | UI em PyQt6 | `pyproject.toml:22` | 089c5e8 |
| F-11 | 43 arquivos de teste, 648 testes, hardware e torch mockados; CI windows-latest | `tests/`, `.github/workflows/ci.yml` | 089c5e8 (levantamento) |
| F-12 | Não há ADRs; conhecimento de arquitetura está em CLAUDE.md e .claude/rules/*.md | `.claude/rules/` (7 arquivos) | 089c5e8 |

### Captura
| Id | Fato | Evidência | Conferido em |
|---|---|---|---|
| F-13 | Mic via sounddevice (float32 mono, 16 kHz default); 2º mic opcional | `audio_capture.py:52-58,506-524`, `config.py:9` | 089c5e8 |
| F-14 | Áudio do sistema: modo legado WASAPI loopback do dispositivo (pyaudiowpatch) ou modo por app (Win11) via `ActivateAudioInterfaceAsync("VAD\\Process_Loopback")`, ctypes/comtypes, 48 kHz 2ch float32, mixer de 10 ms | `audio_capture.py:117-182`, `_process_com.py:409-476,514`, `process_audio_capture.py:359-407` | 089c5e8 |
| F-15 | A captura por app tem invariantes COM aprendidos em incidente: handler com IAgileObject, path literal, formato do Initialize e não do GetMixFormat (pitch-shift em #22), nunca cachear o gerador de pacotes | `.claude/rules/per-app-audio-capture.md:56-82` | 089c5e8 |
| F-16 | Teams/Zoom marcam o áudio da chamada como excluído do loopback por processo; só o loopback de dispositivo captura | `.claude/rules/per-app-audio-capture.md:111-118` | 089c5e8 |
| F-17 | Callback de áudio nunca toca disco: ChunkWriter em thread grava WAV PCM16 com flush a cada 5 s (antes: MemoryError em gravações longas) | `chunk_writer.py:3-7,29-47,107-126` | 089c5e8 |
| F-18 | Arquivos por gravação: mic_audio.wav, system_audio.wav, combined_audio.wav (mix 0,5/0,5 normalizado a 0,95), opcionalmente MP3 via ffmpeg no lugar dos WAV | `audio_capture.py:611-646`, `recorder.py:180-215` | 089c5e8 |
| F-19 | Fim de reunião = app de reunião solta o microfone (registro ConsentStore\microphone, LastUsedTimeStop==0), polling 2 s, prompt após 20 s; motivo: loopback para de entregar pacotes e o Teams mantém a sessão aberta | `meeting_end.py:6-9,20-21,49`, `main_window.py:87-89` | 089c5e8 |

### Pipeline e concorrência
| Id | Fato | Evidência | Conferido em |
|---|---|---|---|
| F-20 | Um processo só; QThreads para transcrição, diarização, live, resumo; Recorder.stop roda na thread da GUI (mix e ffmpeg inclusos) | `recorder.py:141,167`, `main_window.py:1700` | 089c5e8 |
| F-21 | Fila serial de jobs (transcrever → diarizar → exibir); `_transcription_busy` cobre os 3 workers; todo caminho terminal drena a fila | `main_window.py:878-883,893-894,963-969`, `.claude/rules/transcription-pipeline.md:9-13` | 089c5e8 |
| F-22 | Worker leva a sessão em que nasceu; handlers não leem a sessão exibida (causa: corrupção cruzada entre gravações, #19–#21) | `.claude/rules/transcription-pipeline.md:3-7` | 089c5e8 |
| F-23 | GPU compartilhada só por `_GENERATE_LOCK` (um generate por vez); modelos residentes entre gravações por design | `openvino_whisper.py:208-215`, rules `transcription-pipeline.md:75-81` | 089c5e8 |
| F-24 | Fechar o app: `_closing` antes do stop, cancel cooperativo, wait(5000), terminate como último recurso (QThread destruída rodando aborta o processo) | `main_window.py:1790-1843` | 089c5e8 |
| F-25 | Transcrição ao vivo: só intel_gpu + auto-transcribe; lê os WAV crescendo a cada 10 s, só fala assentada (3 s), lotes ≥ 30 s; no Stop só falta a cauda (7,8 s vs 60 s numa reunião de 7,4 min); falha → fallback para worker normal | `live_transcriber.py:38-40,128-153,299-316`, rules `transcription-pipeline.md:193-220` | 089c5e8 |
| F-26 | Diarização não é ao vivo; texto aparece antes da diarização (preview compartilha objetos de segmento) | rules `transcription-pipeline.md:24-38` | 089c5e8 |
| F-27 | Seleção de motor: `transcription.device` cpu/cuda/intel_gpu; intel_gpu falha → CPU faster-whisper int8; cuda usa float16; diarização pyannote em CUDA ou CPU, só o embedding vai à GPU Intel | `config.py:28-38`, `transcriber.py:172-204,268-302`, `diarizer.py:17-30,154-155` | 089c5e8 |

### Dados, modelos, IA, instalação
| Id | Fato | Evidência | Conferido em |
|---|---|---|---|
| F-31 | Gravação = pasta `recording_YYYYMMDD_HHMMSS` com metadata.json, transcript.json {segments[start,end,text,speaker,confidence,original_text?,speaker_name?],language,duration}, transcript.txt, speaker_names.json, notes.txt, summary.md, action_items.json, chat_history.json, embeddings.npz, speaker_embeddings.json, voice_matches.json | `recorder.py:63-77,144-148`, `transcriber.py:44-82`, `voice_profiles.py:42-43`, `embedding_cache.py:20,53` | 089c5e8 (levantamento) |
| F-32 | ~/.talktrack/settings.json com seções audio, output, transcription, diarization, ai, general, ui; sem versão; chaves faltantes vêm do default; corrompido vira .bak | `config.py:7-70,89,107-112` | 089c5e8 |
| F-33 | Segredos (HF token, API keys) em texto puro no settings.json | `config.py:38,47`, `settings_dialog.py:643-644` | 089c5e8 |
| F-34 | voice_profiles.json {version:1, contributions[{recording,speaker,name,model,embedding 256}]}; perfil = média unitária; cosseno, limiar 0,75 | `voice_profiles.py:39,45,88-120,334-348` | 089c5e8 |
| F-35 | embeddings.npz é formato numpy (model, hashes, vectors) | `embedding_cache.py:20,53-54` | 089c5e8 |
| F-36 | Modelos baixados do HF no primeiro uso para ~/.cache/huggingface/hub; pyannote community-1 gated via token | `openvino_whisper.py:58,100-108`, `diarizer.py:78-81,139-146` | 089c5e8 |
| F-37 | IA: 8 provedores (none, claude, openai, grok, groq, gemini, mistral, local llama-cpp) com complete() e embed(); resumo, action items, chat (12k chars), busca semântica com all-MiniLM-L6-v2 local | `provider_factory.py:9-59`, `provider.py:10-33`, `chat.py:5`, `search_index.py` | 089c5e8 |
| F-38 | Instalação: git clone + start.bat (uv sync / pip) + atalho no Menu Iniciar; sem atualizador; torch CPU por padrão, CUDA por extra | `.claude/rules/packaging-and-launch.md:3-30`, `README.md:67,71` | 089c5e8 |
| F-40 | Perfis só casam dentro do mesmo `model`, gravado como "pyannote/speaker-diarization-community-1" | `voice_profiles.py:28` | 089c5e8 |
| F-41 | settings.json lido uma vez no início e regravado inteiro a cada set(): com dois apps abertos, último a salvar ganha; chaves desconhecidas são preservadas no merge | `config.py:80-104,133-142` | 089c5e8 |
| F-42 | voice_profiles.json relido antes de cada escrita, gravação atômica | `voice_profiles.py:268-325` | 089c5e8 |
| F-43 | Gravação órfã (sem metadata.json, ex.: crash) é recuperada ao listar, com `recovered: true` | `app/ui/recordings_list.py:105-128` | 089c5e8 |
| F-44 | NAudio.Wasapi 2.2.1 já implementa process loopback (AudioClientProcessLoopbackParams, IncludeTargetProcessTree, ActivateAudioInterfaceAsync) | símbolos no binário `lib/netstandard2.0/NAudio.Wasapi.dll` do pacote nuget | 2026-10-23 |
| F-39 | UI: janela principal (painel esquerdo 400 px com controles, medidores, waveform, fontes, lista de gravações; abas Transcript/Notes/Summary/Action Items/Chat), Settings com 5 abas, 6 diálogos, bandeja | `main_window.py:126-284`, `settings_dialog.py:114-392`, `tray_icon.py:85-102` | 089c5e8 (levantamento) |

## Drivers
| Id | Driver | Tipo | Origem |
|---|---|---|---|
| DR-01 | Mesma qualidade de transcrição e diarização do app Python (paridade medida na PoC é o piso) | qualidade | F-02 |
| DR-02 | Quando o usuário clicar Stop numa reunião de 50 min com transcrição ao vivo, o texto com falantes aparece em menos tempo que hoje | qualidade (desempenho) | F-03, F-25 |
| DR-03 | Captura não pode falhar nem estalar durante a reunião, mesmo com a inferência ocupando CPU/GPU | qualidade (confiabilidade) | F-17, F-23 |
| DR-04 | Gravações, settings e perfis de voz atuais abrem no app novo sem perda | restrição | enquadramento |
| DR-05 | Projeto público: terceiros instalam sem Python, sem clonar; licenças respeitadas; pesos gated não redistribuídos | restrição | enquadramento, F-05, F-09 |
| DR-06 | Roda em máquina sem GPU Intel (com degradação de velocidade, não de função); NVIDIA acelerada fica fora da v1 | restrição | usuário 2026-10-23, F-27 |
| DR-07 | v1 só Windows; multiplataforma é objetivo posterior, então o que for específico de Windows fica isolado | restrição | usuário 2026-10-23, F-14 |
| DR-09 | Lê gravações e ~/.talktrack no lugar, nos mesmos formatos; os dois apps ficam instalados durante a transição, mas não rodam ao mesmo tempo | restrição | usuário 2026-10-23, F-31..F-35 |
| DR-10 | v1 inclui captura por app (Win11), transcrição ao vivo e busca semântica; resumo, ações e chat de IA ficam para depois | escopo | usuário 2026-10-23 |
| DR-08 | Um desenvolvedor, fluente em .NET | restrição organizacional | enquadramento |

## Premissas
| Id | Premissa | Quem confirma | Se cair, afeta |
|---|---|---|---|
| PR-03 | Licença da cópia sherpa-onnx da segmentação 3.0 (MIT) e do PLDA do community-1 (CC-BY-4.0?) permitem o uso proposto | autor, lendo os model cards antes de publicar | D-05 |
| ~~PR-04~~ (confirmada, F-46) | O WeSpeaker público com o grafo cortado antes do pooling + pooling ponderado em C# reproduz o embedder da PoC (mesmos scores de perfil, mesma diarização) | medição na PoC | D-05, DR-01, DR-04 |
| ~~PR-02~~ (confirmada, F-45) | OpenVINO GenAI na CPU transcreve large-v3-turbo int8 em tempo aceitável (não medido; o Python usa faster-whisper int8 na CPU) | medir na PoC | D-04 |

## Decisões (lista inicial, fase 3 preenche opções)
### D-01 · Framework de UI
- Status: Aceita · Drivers: DR-07, DR-08
- Opções: WPF (maduro, só Windows, UI reescrita na v2) / WinUI 3 (só Windows, ferramentas ásperas) / Avalonia (XAML tipo WPF, multiplataforma, render Skia)
- Decisão: Avalonia. Código específico de Windows (captura COM, registro do microfone, Menu Iniciar, AppUserModelID) em projeto Platform.Windows atrás de interfaces.
- Descartado: WPF agora e Avalonia depois (paga a UI duas vezes).
- Mecanismo não óbvio? não

### D-02 · Modelo de processos
- Status: Aceita · Drivers: DR-03, DR-07
- Opções: A processo único / B UI+captura e worker de inferência / C três processos (UI, captura, inferência) / D UI e captura+inferência
- Decisão: C. A gravação sobrevive a crash da UI e a crash/trava da GPU; cancelar inferência = matar o worker; áudio trafega por disco (WAV), IPC só leva comandos, estado e níveis.
- Descartadas: A (crash nativo leva a gravação), B (crash de UI leva a gravação), D (junta GPU e captura, os dois que mais crasham).
- Consequências: captura vira serviço com estado próprio (sessão, gravando/parado, níveis); UI é cliente e pode fechar/reabrir; 3 binários e 2 canais de IPC.
- Mecanismo não óbvio? sim (ADR mantém alternativas)
- Registro: o usuário primeiro entendeu B como "tudo separado"; esclarecido, escolheu C.

### D-03 · Orquestração, concorrência e IPC
- Status: Aceita · Drivers: DR-02, DR-03 · Depende de: D-02
- 3a Dono da sessão e da fila: Host (processo de captura), processo do usuário iniciado pela UI ou no login, não Windows Service (sessão 0 não enxerga a sessão de áudio nem o HKCU do usuário, de onde vem o sinal de fim de reunião, F-19). Ao parar, o Host enfileira o job e manda o worker processar, com a UI aberta ou não. Descartado: fila na UI (fechou a janela, a fila para).
- 3b Concorrência: jobs seriais (transcrever → diarizar → salvar), como hoje (F-21); um worker de inferência com fila interna com prioridade, em que lotes ao vivo passam à frente dos lotes do job na fronteira de lote (≤ 60 s, único ponto em que o OpenVINO solta a GPU). Mantém a regra de sessão por job (F-22). Descartado na v1: pipeline entre jobs (ganho raro, complica a regra de sessão).
- 3c IPC: named pipe + StreamJsonRpc; interfaces C# são o contrato; eventos para níveis e progresso; funciona em Linux/macOS (Unix socket). Descartado: gRPC (contrato entre linguagens não compra nada; exige Kestrel).
- 3d Escritor único: o Host é o único que grava na pasta da gravação; o worker devolve resultados por IPC (aceito 2026-10-23).
- Consequências: o worker é stateless entre jobs exceto pelos modelos residentes (F-23); se morrer, o Host o sobe de novo e reenfileira o job.
- Mecanismo não óbvio? sim (prioridade na fronteira de lote)

### D-04 · Motores por hardware
- Status: Aceita (PR-02 confirmada por F-45) · Drivers: DR-01, DR-06
- Decisão: VAD Silero e segmentação pyannote em ONNX Runtime CPU; Whisper em OpenVINO GenAI GPU com fallback OpenVINO GenAI CPU (mesmo motor); embeddings WeSpeaker pela C API do OpenVINO (mesmo runtime 2026.4.1 do GenAI) na GPU, fallback CPU no mesmo runtime. NVIDIA fora da v1. Revista em 2026-12: ver ADR-16 no README da arquitetura (Whisper no whisper.cpp CUDA, embedder no ONNX Runtime DirectML).
- Revisto em 2026-10-23 (implementação): o EP OpenVINO do ONNX Runtime foi descartado porque traz outro openvino.dll (F-47).
- Plano B se PR-02 cair: Whisper.net (whisper.cpp) em CPU como fallback.

### D-05 · Modelos e licenças
- Status: Aceita · a confirmar (PR-03) · Drivers: DR-05, DR-01
- Decisão: Whisper turbo int8 OpenVINO baixado do HF no primeiro uso (público, ~800 MB). No instalador: Silero VAD (MIT), segmentação 3.0 ONNX do release sherpa-onnx (mesmo arquivo da PoC, paridade F-02), WeSpeaker resnet34_LM público (CC-BY-4.0) cortado antes do pooling. PLDA do community-1 baixado com o token HF do usuário e transformado em .NET. Nada gated é redistribuído.
- Descartado: A, baixar tudo via token e injetar pesos PyTorch num grafo ONNX próprio (código mais difícil do port, sem ganho de qualidade).
- Consequências: o token continua exigido para diarização (igual ao upstream); THIRD-PARTY-NOTICES lista modelos e atribuição CC-BY.

### D-06 · Compatibilidade de dados
- Status: Aceita · Drivers: DR-04, DR-09
- Decisão: gravações e voice_profiles.json lidos e gravados no lugar, JSON via JsonNode preservando campos desconhecidos, gravação atômica, releitura antes de escrever, `model` = "pyannote/speaker-diarization-community-1" (F-40); leitor/escritor .npy próprio para embeddings.npz. settings.json do Python importado uma vez para ~/.witnix/settings.json próprio, mesma pasta de gravações.
- Descartado: compartilhar settings.json (último a salvar ganha, F-41; valores específicos do Python como device "cuda").
- Consequências: formatos de arquivo do Python viram contrato; mudança no upstream pode quebrar a leitura → testes de contrato com amostras reais.

### D-07 · Segredos
- Status: Aceita · Drivers: DR-05
- Decisão: ISecretStore; Windows Credential Manager; token HF importado do settings.json na primeira execução; .NET nunca grava segredo em texto puro. libsecret/Keychain na v2.
- Descartado: texto puro.

### D-08 · Distribuição e atualização
- Status: Aceita · Drivers: DR-05, DR-07
- Decisão: Velopack + GitHub Releases; Setup.exe por usuário em %LocalAppData%, sem admin; atualização delta; .NET self-contained; DLLs OpenVINO e modelos pequenos dentro; Whisper baixado no primeiro uso.
- Descartados: MSIX (certificado ou Store; virtualização de registro/arquivos é risco para o Host que lê HKCU e escreve em ~/.talktrack), zip (sem update).
- Consequência: sem assinatura, SmartScreen avisa no primeiro download (pendência PD-02).

### D-09 · MVP em ondas
- Status: Aceita · Drivers: todos
- Onda 0 fundação: solution, contratos IPC, leitores de formato com testes de contrato sobre amostras reais, CI, instalador vazio.
- Onda 1 substitui o Python no básico: Host com mic + loopback de dispositivo, ChunkWriter, mix; worker pós-Stop (VAD, ASR, diarização, perfis); UI gravar/parar, lista, transcrição, nomear falantes, configurações, setup do token.
- Onda 2 paridade de uso: transcrição ao vivo, fim de reunião, bandeja, medidores e waveform, captura por app (invariantes COM como testes).
- Onda 3 v1: busca semântica (MiniLM ONNX), edição de segmentos, status do sistema, empacotamento final; lê MP3, não gera.
- Depois: IA generativa, gerar MP3, NVIDIA, Linux/macOS, pipeline entre jobs.
- Motivo de captura por app na onda 2: parte mais frágil (F-15) e o Teams só é capturado por loopback de dispositivo (F-16).

### D-10 · Relação com o upstream
- Status: Aceita · Drivers: DR-05
- Decisão: repo novo "Witnix" (nome a confirmar com o mantenedor, PD-03); README declara port; LICENSE MIT com o copyright do original e o do autor (partes derivadas: plan_batches, TimeMap, VBx, perfis).
- Descartado: fork no GitHub (histórico Python junto, marcado como fork para sempre, sem merge de volta).

## Revisão (fase 5) · achados e tratamento
Corrigidos no caderno/documento (conferidos no código):
- Linhas de per-app-audio-capture.md: invariantes `:5-50`, opt-out Teams/Zoom `:60-71` (erro meu: numeração de cat concatenado).
- voice_profiles.json guarda contribuições por (gravação, falante), média calculada na leitura (`voice_profiles.py:252-260`).
- Perfis de voz são opt-in (`config.py:41-43`, dado biométrico): mantido; Host só grava speaker_embeddings/voice_matches com a opção ligada.
- Segmentação sherpa é conversão de pyannote/segmentation-3.0 (MIT, CNRS, gated no HF) (`PoC models/sherpa-onnx-pyannote-segmentation-3-0/LICENSE:3`) → D-05 muda: baixada no 1º uso do release do sherpa-onnx, fora do instalador.
- Embedder distribuível (WeSpeaker público cortado + pooling em C#) nunca medido → PR-04 nova; D-05 segue a confirmar.
- Python recupera pasta sem metadata.json com mais de 10 min (`recordings_list.py:63-71,101`); NTFS não atualiza mtime da pasta quando o WAV cresce → Host grava metadata.json provisório (started_at, sem stopped_at) no início; também serve à recuperação do próprio .NET. Os apps não rodam ao mesmo tempo (usuário).
- SimpleDiarizer (Você/Remoto, sem token) entra na v1 (`main_window.py:978-994`).
- Cancelar = matar o Worker na hora; custo: recarga de modelos no próximo job (Whisper CPU 4,4 s; GPU com cache de compilação).
- Duas filas: jobs (Host, persistida em ~/.witnix/jobs.json; ao subir, gravações paradas sem transcript voltam) e lotes (Worker, em memória, perdidos se o Worker morre: lotes ao vivo são refeitos a partir de done_until). "Lote" = trecho de até 60 s de fala no Whisper, ou 32 janelas no embedding.
- Segunda tentativa após queda do Worker roda na CPU; timeout de lote = 3x a duração de áudio do lote, mínimo 60 s; falha do ao vivo → job normal (F-25).
- Ao vivo: opt-in e com auto-transcribe, como hoje; na CPU desligado por padrão.
- Prioridades: Worker BelowNormal, Host AboveNormal, thread de áudio MMCSS "Pro Audio".
- Busca semântica: worker calcula, Host grava `embeddings.dotnet.npz` próprio (sem disputa com o cache do Python, sem provar equivalência numérica); MiniLM baixado no 1º uso da busca.
- Chaves de IA não importadas na v1.
- Leitura de MP3 sobe para a onda 1 (sem fallback WAV em bibliotecas MP3).
- Logs sem texto de reunião nem nomes; retenção 14 dias; "Abrir pasta de logs" no menu Ajuda.
- Rollback: Velopack não guarda versão anterior por padrão → rollback = instalar o release anterior; dados não mudam de formato.
- 2,5–3 GB: pico de working set medido na PoC (`peak_working_set_mb` nos JSON de out-ov).
- Paridade medida vale para o texto pós-Stop; ao vivo no Python tem concordância 0,886 com o normal.
- D-10: nome "a confirmar".
- Downloads (Whisper, PLDA, segmentação, MiniLM): retomada, verificação de hash, mensagem clara se o HF estiver fora; sem token ou sem PLDA → SimpleDiarizer.
Discordado: "fallback no mesmo motor não cobre falha do OpenVINO" — no Python o motivo era pacote ausente/driver; no .NET o OpenVINO vai no instalador e o plugin CPU não usa o driver da GPU. Mantido; Whisper.net é plano B se o OpenVINO não carregar.
Aceitos pelo usuário:
- Pipe: PipeOptions.CurrentUserOnly nos dois canais; Worker aceita só o Host que o criou (segredo na linha de comando).
- Ciclo de vida do Host (D-11 nova): sobe com a UI; instância única (mutex nomeado); fechar a janela → bandeja; Sair → pede para parar a gravação e encerra os três; UI caiu → Host relança; update do Velopack só sem gravação e sem job; Worker residente enquanto o app está aberto; iniciar com o Windows fora da v1.
- Escopo: entram notas, 2º mic, mute/ganho, aviso de captura silenciosa, tocar trecho, exportar TXT, localizar/substituir, desfazer, renomear, excluir em lote, gerenciar perfis, idioma. Ficam para depois: parada por silêncio, gravação automática, escolha de modelo, exportar SRT/JSON.

## Consolidação (fase 4)

### Item novo de D-03 (Aceito)
- Host é o único escritor da pasta da gravação: o worker devolve resultados por IPC e o Host grava transcript.json, speaker_embeddings.json, voice_matches.json. Motivo: um escritor por pasta mantém a regra de sessão (F-22) e evita meio-arquivo se o worker morrer.

### Contêineres
- Witnix.App (Avalonia): telas; cliente do Host; pode fechar e reabrir.
- Witnix.Host (processo do usuário): captura (NAudio), ChunkWriter, mix, fim de reunião, sessão, fila de jobs, escritor único das pastas; sobe e vigia o worker.
- Witnix.Worker: VAD, Whisper (OpenVINO GenAI), diarização (ORT CPU + OpenVINO EP), perfis; modelos residentes; fila interna com prioridade ao vivo.
- Dados: pasta de gravações (compartilhada com o Python), ~/.talktrack/voice_profiles.json (compartilhado), ~/.witnix/ (settings, logs, cache OpenVINO).
- Externos: Windows (WASAPI, registro ConsentStore, Credential Manager), Hugging Face (Whisper, PLDA), GitHub Releases (atualização), TalkTrack Python (coexiste pelos arquivos), app de reunião (Teams).

### Estrutura da solution
- Witnix.Core: modelos e formatos (gravação, transcript, perfis, .npy), sem dependência de plataforma
- Witnix.Contracts: interfaces e DTOs do IPC (StreamJsonRpc)
- Witnix.Inference: VAD, OvWhisper, fbank, segmentação, embeddings, VBx/PLDA (vindo da PoC)
- Witnix.Audio: abstrações de captura, ChunkWriter, mixer, resampler
- Witnix.Platform.Windows: NAudio WASAPI (mic, loopback, por processo), ConsentStore, Credential Manager, Menu Iniciar/AUMID
- Witnix.Host, Witnix.Worker, Witnix.App: executáveis
- tests/: um projeto por biblioteca + Contract.Tests com amostras reais de gravação

### Operação e falhas
- Worker morre ou trava (GPU): Host detecta o pipe caído ou timeout de lote, mata e sobe de novo, reenfileira o job uma vez; segunda falha → job falha e a gravação fica com o que já existe (áudio sempre salvo).
- GPU falha ao carregar ou no meio: worker cai para CPU no mesmo motor (D-04), como o Python faz (F-27).
- UI morre: Host segue gravando; UI reabre e reconecta.
- Host morre: arquivos no disco até o último flush (5 s, F-17); na próxima subida, gravação órfã recuperada como no Python (F-43) e job oferecido.
- Cancelar job: Host manda cancelar; se o lote não termina em 2 s, mata o worker.
- Logs: um arquivo rotativo por processo em ~/.witnix/logs; tempos de cada etapa do job no log (VAD, ASR, segmentação, embeddings, VBx).
- Versão: os 3 exes no mesmo pacote; handshake de versão no connect.

### Fluxos dinâmicos a desenhar
- Gravação com transcrição ao vivo → Stop → job (caminho crítico, DR-02)
- Worker trava no meio do job (caminho de falha, DR-03)

## Pendências
| Id | O que falta | Impacto (o que bloqueia) | Quem resolve | Marco |
|---|---|---|---|---|
| ~~PD-05~~ | resolvida: F-46 | — | — | — |
| PD-01 | Conferir licenças da segmentação sherpa-onnx e do PLDA community-1 (PR-03) | D-05; release público | autor | antes da onda 3 |
| PD-02 | Decidir assinatura de código (Azure Trusted Signing ~US$10/mês ou aceitar SmartScreen) | experiência de instalação | autor | onda 3 |
| PD-03 | Avisar o mantenedor do TalkTrack e confirmar o nome Witnix | D-10; release público | autor | antes da onda 3 |
| ~~PD-04~~ | resolvida: F-45 | — | — | — |

## Riscos
| Id | Risco | Probabilidade · impacto | Mitigação | Dono |
|---|---|---|---|---|
| RI-01 | Captura por app repete os bugs de bring-up do Python (F-15) | baixa · alto (NAudio já implementa, F-44) | usar NAudio; invariantes de F-15 como testes; loopback de dispositivo primeiro (onda 1) | autor |
| RI-02 | Mudança de formato no upstream quebra a leitura no lugar (D-06) | média · médio | testes de contrato com amostras reais; campos desconhecidos preservados | autor |
| RI-03 | Coexistência: os dois apps processando a mesma gravação ao mesmo tempo sobrescrevem transcript.json | baixa · médio | documentar "um app por vez grava"; .NET usa escrita atômica; o upstream não tem trava entre processos | autor |
| RI-05 | Antivírus corporativo (Bitdefender Endpoint Security, nesta máquina) barra a execução de .exe novo e sem assinatura: o App e o Host publicados recebem "Acesso negado" no CreateProcess, com AppLocker liberando | alta em ambiente corporativo · alto | assinatura de código (PD-02) passa a ser necessária para o público corporativo; até lá, exclusão pelo TI | autor |
| RI-04 | IPC adiciona modos de falha (pipe caído, versões diferentes entre exes) | média · baixo | os 3 exes saem no mesmo pacote; handshake de versão; Host reinicia o worker | autor |

## Perguntas abertas desta rodada
- [ ] Confirmar a frase do problema
- [ ] revisão da fase 5 rodando

## Registro
- 2026-10-23 · Onda 3 implementada (local): busca textual e semântica (MiniLM ONNX, cos ≥ 0,999 vs sentence-transformers; cache embeddings.dotnet.npz gravado pelo Host; 2ª busca 0,1 s), localizar/substituir, desfazer/refazer, notas, exportar TXT, exclusão em lote, perfis de voz, status do sistema, atualização aplicada ao sair, máximo de falantes. Instalador 104 MB (sem WPF transitivo do StreamJsonRpc e sem PDBs nativos). Trimming não aplicado: Avalonia e StreamJsonRpc usam reflexão, e o grosso é o OpenVINO (120 MB). Falta: waveform ao vivo; antes do release público, as pendências (licenças, mantenedor, assinatura) e publicar o embedder como asset do release models-1.
- 2026-10-23 · ADR-15 aceita pelo usuário (NAudio).
- 2026-10-23 · Onda 2 implementada (local): aviso de fim de reunião (registro do microfone, contagem de 60 s no Host), transcrição ao vivo (Worker sem estado, porta de prioridade por lote na GPU; reunião de 15 min: cauda de 8,9 s após o Stop contra 129 s, WER 6,9%), bandeja, segundo microfone, ganho, captura por app (NAudio process loopback, testada no hardware). ADR-15 implementada com NAudio: falta o aceite formal do usuário. Falta da onda 2: waveform ao vivo.
- 2026-10-23 · Onda 1 implementada (local): Worker (modelos com download verificado e reuso do cache HF, transcrição, diarização, Você/Remoto), captura NAudio 3 (WasapiRecorder, MMCSS, loopback com lacunas preenchidas pelo relógio — melhoria sobre o Python), Host (sessão, metadata provisório, fila persistida, watchdog 3 min, retry na CPU, recuperação, import de settings), UI Avalonia (lista, transcrição com tocar/editar, falantes, configurações, token). E2E numa cópia de reunião real: 4 vozes reconhecidas com os mesmos scores do Python. Instalador 0.2.0: 131 MB. Bitdefender também bloqueia o zstd.exe do vpk (só o delta local; CI não é afetado).
- Pendente da onda 1, fica para a 2: aplicar update do Velopack só ocioso (ainda não há checagem de update), mín./máx. de falantes ignorados pela diarização .NET.
- 2026-10-23 · Inference portada (commit c72d228). D-04 ajustada: embedder pela C API do OpenVINO, não pelo EP do ONNX Runtime (F-47, F-48).
- 2026-10-23 · Onda 0 implementada localmente: solution (8 projetos + 3 de teste), Core (formatos, perfis com paridade 70/70 contra o Python, settings + import, ISecretStore), IPC (CurrentUserOnly, segredo via stdin, versão), Host/Worker/App esqueleto, Velopack (Setup 84 MB), CI. Bitdefender bloqueia exe não assinado (RI-05).
- 2026-10-23 · PR-04 confirmada (F-46). Embedder distribuível = WeSpeaker público + pooling pyannote, gerado por script no build do release (CC-BY permite derivado com atribuição) e baixado no 1º uso do release do Witnix. Usuário: GitHub só no final, 1 commit com squash.
- 2026-10-23 · Fase 6: README recomposto (15 ADRs), checklist ok, artefato publicado.
- 2026-10-23 · Fase 5: 3 bloqueios, ~20 correções; tratados acima. Usuário: apps não rodam ao mesmo tempo; segmentação baixada do sherpa; D-11 ciclo de vida do Host aceita; escopo classificado.
- 2026-10-23 · PR-02 confirmada: OV CPU 2,6x mais rápido que faster-whisper CPU e mais próximo do texto da GPU. D-04 → Aceita. Fase 5 lançada.
- 2026-10-23 · D-03 item 3d (Host escritor único) aceito.
- 2026-10-23 · Fase 3 fechada. Fase 4: contêineres, estrutura, operação e falhas no caderno; NAudio cobre process loopback (F-44), RI-01 rebaixado.
- 2026-10-23 · D-08 (Velopack), D-09 (ondas 0–3), D-10 (repo novo) aceitas.
- 2026-10-23 · D-05 aceita a confirmar (cópias públicas + token só p/ PLDA). D-06 aceita (dados no lugar, settings importado). D-07 aceita (Credential Manager).
- 2026-10-23 · D-03 aceita (Host dono da fila, jobs seriais com prioridade ao vivo, StreamJsonRpc). D-04 aceita a confirmar; medição OpenVINO CPU vs faster-whisper CPU disparada.
- 2026-10-23 · D-01 aceita (Avalonia). D-02 aceita (C, três processos).
- 2026-10-23 · Drivers fechados: sem NVIDIA na v1, Windows agora e multiplataforma depois, dados lidos no lugar, MVP = captura por app + ao vivo + busca semântica (sem IA generativa). Fase 3 iniciada.
- 2026-10-23 · Fase 1 concluída (dois levantamentos + regras do repo). Fase 2: drivers em rascunho, 10 decisões listadas.
- 2026-10-23 · Fase 0: pasta no repo novo, projeto público, porte solução, vistas C4 1-2 + pipeline + estrutura da solution.

## Cobertura (fase 6)
| Item | Destino | Motivo |
|---|---|---|
| F-20 Recorder.stop na thread da GUI | descartado | no .NET o mix roda no Host, fora da UI |
| F-39 inventário de telas e abas | corpo (escopo) | convertido em lista de entra/fora |
| F-37 provedores de IA | corpo (fora da v1) | IA fora da v1 |
