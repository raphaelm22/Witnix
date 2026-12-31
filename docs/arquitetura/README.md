# Witnix

Witnix é um fork do TalkTrack (Python), reescrito em .NET: o mesmo app de gravar, transcrever e identificar quem falou em reuniões. Espera menos depois do Stop, instala sem Python e abre no lugar as gravações e os perfis de voz do TalkTrack. Hoje roda no Windows e no macOS.

Versão 2 · 2026-12-24 · Aplicativo publicado
Descreve o Witnix 1.6.0, em beta nessa data (a última versão estável é a 1.5.1).
Base: TalkTrack (Python) no commit `089c5e8`, regras do repositório em `.claude/rules/`, e a prova de conceito `talktrack-dotnet-poc` medida em 3 reuniões reais de 15, 40 e 50 min.
Selos: **Aceita** (decidida), **Aceita · a confirmar** (decidida, depende de uma premissa aberta), **Proposta** (recomendação ainda não decidida). Diagramas: borda tracejada = peça nova; cinza = sistema ou dado existente que não muda.

## 1. Resumo

**Problema.** O TalkTrack é um app Python com 2,0 GB de runtime, mantido numa stack que o autor do port não domina. O objetivo é um app .NET equivalente e público que:
- grave, transcreva e identifique quem falou com a mesma qualidade;
- espere menos depois do Stop;
- instale sem Python;
- leia as gravações, as configurações e os perfis de voz do TalkTrack atual.

**O que este documento decide**
- **Processos.** UI, Host de captura e Worker de inferência são separados. A gravação sobrevive a uma queda da UI ou da GPU (ADR-01). Um quarto executável, o servidor MCP, é iniciado pelas ferramentas de IA (ADR-17).
- **O Host manda.** Ele é dono da gravação e da fila de jobs e escreve na pasta da gravação. A única exceção são as imagens das notas (capturas de tela e imagens coladas), que o app grava (ADR-02, ADR-03, ADR-04).
- **Jobs seriais.** Os lotes da transcrição ao vivo passam à frente a cada fronteira de lote (ADR-05).
- **IPC e UI.** Os processos se comunicam por named pipe com StreamJsonRpc, restrito ao usuário atual. A UI é Avalonia (ADR-06, ADR-07).
- **Inferência.** No Windows, OpenVINO na GPU Intel, com a CPU como fallback (ADR-08), e CUDA e DirectML na GPU NVIDIA (ADR-16). No macOS, whisper.cpp e ONNX Runtime (ADR-18). Sem GPU no Windows, há um motor leve, o TinyASR (ADR-21).
- **Modelos.** Vêm de fontes públicas, baixados no primeiro uso. A identificação completa de falantes exige o token do Hugging Face (ADR-09, a confirmar).
- **Dados.**
  - Gravações e perfis de voz são lidos e gravados no lugar.
  - A configuração é importada uma vez para um arquivo próprio.
  - O token vai para o Credential Manager ou para o Keychain.
  - Os dois apps ficam instalados lado a lado, mas não rodam ao mesmo tempo (ADR-10, ADR-11, ADR-12).
  - As gravações podem ser organizadas em pastas virtuais (ADR-19).
- **IA.** Um prompt do usuário pode rodar depois da reunião, numa ferramenta de IA instalada (ADR-20).
- **Distribuição.** No Windows, Velopack com atualização pelo GitHub Releases, e um pacote MSIX para a Store. No macOS, um `.dmg` (ADR-13, ADR-14, ADR-18).

**Pendências sem registro de conclusão**
- conferir as licenças da segmentação e do PLDA;
- avisar o mantenedor do TalkTrack e confirmar o nome;
- assinar o código.

## 2. Contexto

### O ponto de partida

Esta subseção descreve o TalkTrack e a prova de conceito, que são a base das decisões.

**App Python**
- **Tamanho e stack.**
  - ~14,4 mil linhas, das quais ~8 mil de UI em PyQt6 (`TalkTrack/pyproject.toml:22`; contagem por `wc -l app/**/*.py`).
  - 648 testes, com hardware e torch mockados.
  - Licença MIT (`TalkTrack/LICENSE:1-3`).
  - Não há ADRs. As regras de arquitetura estão em `CLAUDE.md` e `.claude/rules/*.md`.
- **Tudo roda num processo.**
  - Transcrição, diarização, transcrição ao vivo e resumo rodam em QThreads.
  - Os jobs passam por uma fila serial (transcrever → diarizar → exibir), e o "ocupado" cobre os três workers (`TalkTrack/app/main_window.py:878-883`).
  - A GPU é compartilhada só por um lock em volta de `generate()` (`TalkTrack/app/transcription/openvino_whisper.py:208-215`).
  - Os modelos ficam residentes entre gravações, por design. Carregar custa de segundos a dezenas de segundos (`TalkTrack/.claude/rules/transcription-pipeline.md:75-81`).
- **Cada worker leva a gravação em que nasceu.** Os handlers não leem a gravação exibida. Ler a exibida corrompia uma gravação com o resultado de outra (`TalkTrack/.claude/rules/transcription-pipeline.md:3-7`).
- **O texto editado durante a diarização entra no resultado final.** A prévia e o worker compartilham os segmentos, e um reabrir do disco copia as edições (`TalkTrack/.claude/rules/transcription-pipeline.md:24-38`).
- **Fechar o app no meio de um job.** Há cancelamento cooperativo, espera de 5 s e `terminate()` como último recurso, porque uma QThread destruída em execução aborta o processo (`TalkTrack/app/main_window.py:1790-1843`). O OpenVINO só pode ser interrompido entre lotes de 60 s (`TalkTrack/app/transcription/openvino_whisper.py:11-17`).
- **Captura.**
  - O microfone usa sounddevice.
  - O áudio do sistema usa loopback WASAPI do dispositivo ou, no Windows 11, loopback por processo via COM (`TalkTrack/app/recording/_process_com.py:409-476`).
  - A captura por processo tem invariantes que nasceram de bugs reais: handler com `IAgileObject`, formato do `Initialize` em vez do `GetMixFormat`, gerador de pacotes nunca reutilizado (`TalkTrack/.claude/rules/per-app-audio-capture.md:5-50`).
  - Teams e Zoom excluem o áudio da chamada da captura por processo. Para eles, só o loopback do dispositivo funciona (`TalkTrack/.claude/rules/per-app-audio-capture.md:60-66`).
- **O callback de áudio nunca toca o disco.** Uma thread grava WAV PCM16 com flush a cada 5 s. O buffer em RAM de antes causava MemoryError em gravações longas (`TalkTrack/app/recording/chunk_writer.py:3-7`).
- **Fim de reunião.** É detectado quando o app de reunião solta o microfone, lido no registro `HKCU\...\ConsentStore\microphone` a cada 2 s (`TalkTrack/app/recording/meeting_end.py:6-9,20-21`). O loopback não serve de sinal: para de entregar pacotes, e o Teams mantém a sessão de áudio aberta.
- **Transcrição ao vivo.**
  - É opt-in, só com GPU Intel e com transcrição automática.
  - Lê os WAV enquanto crescem e transcreve a fala assentada (trechos que terminaram há pelo menos 3 s) em lotes de 30 s ou mais.
  - No Stop, falta só a cauda (o trecho final ainda não transcrito). Numa reunião de 7,4 min, o texto saiu 7,8 s depois do Stop, contra 60 s.
  - O texto ao vivo concorda 0,886 com o normal, dentro da variação do próprio Whisper.
  - Se o ao vivo falha, a gravação é transcrita normalmente (`TalkTrack/.claude/rules/transcription-pipeline.md:193-220`).
- **A diarização roda inteira depois do Stop.** Sem token do Hugging Face, uma diarização simples separa "Você" (microfone) de "Remoto" (sistema) (`TalkTrack/app/main_window.py:978-994`).
- **Fallback de motor.** GPU Intel que falha cai para faster-whisper int8 na CPU (`TalkTrack/app/transcription/transcriber.py:172-175`). A diarização usa pyannote na CPU, com só o embedding na GPU Intel.

**Dados em disco**
- **Gravação.** É uma pasta `recording_AAAAMMDD_HHMMSS` (`TalkTrack/app/recording/recorder.py:63-66`), com:
  - áudio: `mic_audio.wav`, `system_audio.wav`, `combined_audio.wav`, ou os `.mp3` no lugar deles quando a saída é MP3, sem WAV de fallback;
  - `metadata.json`, escrito só no Stop;
  - `transcript.json` (`TalkTrack/app/transcription/transcriber.py:44-82`) e `transcript.txt`;
  - `speaker_names.json`, `notes.txt`, `summary.md`, `action_items.json` e `chat_history.json`;
  - `embeddings.npz`, cache da busca semântica em formato numpy, invalidado inteiro quando o modelo muda (`TalkTrack/app/ai/embedding_cache.py:27-36`);
  - `speaker_embeddings.json` e `voice_matches.json` (`TalkTrack/app/transcription/voice_profiles.py:42-43`).
- **Gravação sem `metadata.json` há mais de 10 min.** O app Python a trata como órfã de um crash, cria um `metadata.json` com `recovered: true` e a mostra como "Recovered" (`TalkTrack/app/ui/recordings_list.py:63-71,101`).
- **`~/.talktrack/settings.json`.**
  - Não tem versão. É lido uma vez no início e regravado inteiro a cada mudança (`TalkTrack/app/utils/config.py:80-104`).
  - O token do Hugging Face e as chaves de API ficam nele em texto puro (`TalkTrack/app/utils/config.py:38,47`).
- **Perfis de voz.**
  - São opt-in, desligados por padrão, porque guardam embeddings de voz, que são dado biométrico (`TalkTrack/app/utils/config.py:41-43`).
  - `~/.talktrack/voice_profiles.json` tem versão 1. Guarda contribuições, uma por gravação e falante; o perfil é a média calculada na leitura (`TalkTrack/app/transcription/voice_profiles.py:252-260`).
  - O arquivo é relido antes de cada escrita, com gravação atômica (`TalkTrack/app/transcription/voice_profiles.py:268-325`).
  - Os perfis só casam dentro do mesmo `model`, gravado como `pyannote/speaker-diarization-community-1` (`TalkTrack/app/transcription/voice_profiles.py:28`), com cosseno ≥ 0,75 (`TalkTrack/app/transcription/voice_profiles.py:39`).
- **Instalação.** É `git clone` + `start.bat` (uv ou pip), sem atualizador (`TalkTrack/.claude/rules/packaging-and-launch.md:3-30`). Os modelos são baixados do Hugging Face no primeiro uso. O pyannote community-1 é gated e exige token (`TalkTrack/app/transcription/diarizer.py:78-81`).

**Prova de conceito .NET**

| Reunião | Python: transcrição + diarização | .NET: transcrição + diarização | Acerto de quem falou (Python / .NET) | Diferença de texto |
|---|---|---|---|---|
| 15 min | 136 + 54 = 189 s | 129 + 32 = 161 s | 90,5% / 90,4% | 0,0% |
| 40 min | 284 + 163 = 447 s | 333 + 89 = 422 s | 85,6% / 85,6% | 0,1% |
| 50 min | 436 + 209 = 645 s | 477 + 106 = 583 s | 88,0% / 87,7% | 0,0% |

- **Mesma qualidade no pós-Stop.** O número de falantes é o mesmo, a concordância de quadros com a diarização Python fica entre 99,1% e 99,7%, e os perfis de voz existentes casam com os mesmos scores (`talktrack-dotnet-poc/README.md:8-22`).
- **Como foi portado.**
  - A transcrição usa a C API do OpenVINO GenAI via P/Invoke (`talktrack-dotnet-poc/src/AsrOv/OvWhisper.cs:79-108`), mais um port linha a linha do VAD Silero do faster-whisper (`talktrack-dotnet-poc/src/AsrOv/Vad.cs`).
  - A diarização reimplementa o pyannote community-1 em C#: fbank (as características de áudio de entrada da rede), um passo de WeSpeaker por janela de 10 s, VBx com PLDA.
  - A segmentação roda na CPU e os embeddings no OpenVINO GPU, em paralelo. A diarização fica 1,7–2x mais rápida.
- **O embedder da PoC foi exportado dos pesos gated do pyannote** e não pode ser redistribuído (`talktrack-dotnet-poc/README.md:48-52`).
- **Existe um embedder equivalente montado do WeSpeaker `voxceleb_resnet34_LM` público.** Ele usa o trunk do modelo público, o pooling ponderado do pyannote e a camada `seg_1`, sem a subtração de média que o modelo público faz no fim (`talktrack-dotnet-poc/tools/build_public_embedder.py`).
  - Sai igual ao gated: cosseno 1,0 e diferença máxima de 4,5e-7.
  - Nas 3 reuniões, o acerto de quem falou fica igual (90,4%, 85,6%, 87,7%), a concordância com o Python fica entre 99,2% e 99,7%, e os scores dos perfis de voz são os mesmos (`talktrack-dotnet-poc/out-pub/`).
- **A segmentação usada é a conversão para ONNX do `pyannote/segmentation-3.0`**, publicada pelo projeto sherpa-onnx, sob MIT, copyright CNRS (`talktrack-dotnet-poc/models/sherpa-onnx-pyannote-segmentation-3-0/LICENSE:1-3`).
- **Descartados.**
  - Whisper.net/Vulkan: 1,4–1,7x mais lento.
  - sherpa-onnx como diarizador: só CPU e 70% de acerto.
  - Agrupamento aglomerativo sem VBx: errou o número de falantes em 2 de 3 reuniões (`talktrack-dotnet-poc/README.md:40-44`).
- **Whisper na CPU, reunião de 15,2 min.** A medição está nos arquivos `talktrack-dotnet-poc/out-ov/cpu-ov.log` e `recording_20261016_151340.{net-ovgenai,net-ovgenai-cpu,fw-cpu}.json`.

  | Motor | Tempo | Diferença de texto contra a GPU |
  |---|---|---|
  | OpenVINO GenAI na CPU | 265 s | 4,1% |
  | faster-whisper int8 na CPU (fallback atual do Python) | 700 s | 12,6% |
  | OpenVINO GenAI na GPU (referência) | 129 s | — |

- **Tamanho.**
  - Pico de memória: 2,1–2,7 GB na transcrição e 2,5–3,1 GB na diarização (`peak_working_set_mb` nos resultados da PoC).
  - Runtimes .NET: ~350 MB antes do trimming (a remoção de código não usado na publicação), contra 2,0 GB do `.venv` (`talktrack-dotnet-poc/README.md:57-58`).
- **Captura por processo no NAudio.** O NAudio.Wasapi 2.2.1 já implementa process loopback. O pacote expõe `AudioClientProcessLoopbackParams`, `IncludeTargetProcessTree` e `ActivateAudioInterfaceAsync` em `lib/netstandard2.0/NAudio.Wasapi.dll`.

### Escopo

**O aplicativo faz:**
- **Captura:**
  - microfone, com segundo microfone opcional, mute e ganho;
  - loopback do dispositivo e captura por app (no Windows 11 e no macOS);
  - pausa e continuação de uma gravação;
  - avisos de microfone parado, de som do sistema ausente ou interrompido e de falha ao gravar no disco.
- **Transcrição e falantes:**
  - transcrição ao vivo e pós-Stop;
  - escolha do modelo Whisper;
  - GPU Intel, NVIDIA ou Apple, ou CPU;
  - diarização completa e simples;
  - perfis de voz, opt-in, com tela para gerenciar e excluir.
- **Reunião:** detecção de início (gravação automática) e de fim, microfone que acompanha o do Teams, bandeja, barra flutuante e capturas de tela.
- **Gravações:**
  - lista com renomear, tags e exclusão em lote, pela Lixeira;
  - pastas virtuais;
  - liberar espaço apagando só o áudio;
  - transcrição com tocar trecho, editar, localizar e substituir, e desfazer;
  - notas;
  - exportar TXT e copiar as notas;
  - busca por texto e por significado.
- **IA:** servidor MCP e prompts depois da reunião.
- **Configuração e instalação:**
  - configurações e escolha de idioma;
  - setup do token;
  - leitura de gravações em MP3;
  - iniciar com o Windows e atualização (na instalação pelo Velopack).

**Fica de fora:**
- chat com IA dentro do app;
- parada por silêncio;
- exportar SRT e JSON;
- gerar MP3;
- Linux.

### Drivers

| Driver | Tipo |
|---|---|
| A qualidade de transcrição e de diarização pós-Stop é pelo menos a da PoC, que empata com o Python | qualidade |
| Numa reunião de 50 min com transcrição ao vivo, o texto com falantes aparece depois do Stop em menos tempo que no Python | desempenho |
| A captura não falha nem estala durante a reunião, mesmo com a inferência ocupando CPU e GPU | confiabilidade |
| Gravações, configurações e perfis de voz atuais abrem sem perda. Os dois apps ficam instalados durante a transição, mas não rodam ao mesmo tempo | restrição |
| Terceiros instalam sem Python e sem clonar, as licenças são respeitadas e o instalador não leva peso de modelo gated | restrição |
| O app funciona em máquina sem GPU Intel, mais lento, mas sem perder função | restrição |
| O app roda no Windows e no macOS. O que é específico de cada sistema fica isolado num projeto `Platform` | restrição |
| Um desenvolvedor, fluente em .NET | restrição |

### Premissas

| Premissa | Quem confirma | Se cair, afeta |
|---|---|---|
| As licenças da segmentação 3.0 (MIT, CNRS) e do PLDA do community-1 permitem baixá-los e usá-los como proposto | autor, nos model cards | ADR-09 |

## 3. Arquitetura

### Contexto

```mermaid
flowchart LR
  U["[PESSOA]<br/>Usuário"]
  TT["[SISTEMA]<br/>Witnix"]
  W["[EXTERNO]<br/>Windows ou macOS<br/>áudio · uso do microfone<br/>cofre de segredos"]
  AI["[EXTERNO]<br/>Ferramentas de IA<br/>(Claude Code e outras)"]
  M["[EXTERNO]<br/>App de reunião<br/>(Teams, Zoom)"]
  HF["[EXTERNO]<br/>Hugging Face, releases,<br/>nuget.org e NVIDIA"]
  GH["[EXTERNO]<br/>GitHub Releases"]
  PY["[SISTEMA]<br/>TalkTrack Python"]
  FS[("Gravações e<br/>perfis de voz")]
  U -->|"1 · grava, revisa, nomeia falantes"| TT
  TT -->|"2 · captura áudio, lê uso do microfone, guarda token"| W
  M -.->|"3 · solta o microfone ao fim da chamada"| W
  TT -->|"4 · baixa modelos no primeiro uso"| HF
  TT -->|"5 · verifica e baixa atualização"| GH
  TT <-->|"6 · lê e grava no lugar"| FS
  PY <-->|"6 · (nunca ao mesmo tempo)"| FS
  AI -->|"7 · lê, busca e acrescenta notas (MCP)"| TT
  TT -->|"8 · roda um prompt (opcional)"| AI
  classDef novo stroke-dasharray:5 3,stroke-width:2px
  classDef existente fill:#eeeeee,stroke:#999999
  class TT novo
  class PY,FS existente
```

1. O usuário grava, revisa e nomeia falantes.
2. Captura e detecção de reunião dependem de APIs do sistema. O token fica no Credential Manager ou no Keychain.
3. O sinal de fim de reunião vem do app de reunião soltando o microfone, não do áudio.
4. São baixados no primeiro uso:
   - o Whisper e o PLDA, do Hugging Face (o PLDA com o token);
   - a segmentação, do release do sherpa-onnx;
   - o embedder de voz, dos releases do Witnix;
   - o MiniLM, para a busca por significado;
   - numa GPU NVIDIA, o runtime CUDA, do nuget.org e da NVIDIA (ADR-16).
5. A atualização vem dos releases do GitHub. Na instalação pela Store, vem da Store. No macOS o app não se atualiza.
6. Os dois apps usam as mesmas gravações e os mesmos perfis de voz, um de cada vez.
7. A ferramenta de IA inicia o servidor MCP do Witnix (ADR-17).
8. O Witnix executa a ferramenta pela linha de comando, só se o usuário ligar (ADR-20).

O app novo não se comunica com o app Python: eles só compartilham arquivos.

### Contêineres

```mermaid
flowchart LR
  AI["[EXTERNO]<br/>Ferramenta de IA"]
  subgraph TTN["Witnix (um pacote)"]
    APP["[CONTÊINER]<br/>Witnix.App<br/>Avalonia · bandeja"]
    HOST["[CONTÊINER]<br/>Witnix.Host<br/>captura · sessão · fila de jobs"]
    WK["[CONTÊINER]<br/>Witnix.Worker<br/>VAD · Whisper · diarização · busca"]
    MCP["[CONTÊINER]<br/>Witnix.Mcp<br/>servidor MCP (stdio)"]
  end
  REC[("Pasta de gravações<br/>áudio · metadata · transcript<br/>capturas · folders.json")]
  VP[("~/.talktrack<br/>voice_profiles.json")]
  OWN[("~/.witnix<br/>settings · jobs · logs · modelos")]
  APP <-->|"1 · comandos, estado, níveis<br/>(named pipe do usuário)"| HOST
  HOST <-->|"2 · lotes ao vivo, jobs, resultados"| WK
  HOST -->|"3 · grava áudio, metadata, transcript, notas, pastas"| REC
  WK -.->|"4 · lê áudio (inclusive crescendo)"| REC
  HOST <-->|"5 · lê e grava perfis (opt-in)"| VP
  APP -.->|"6 · lê para exibir"| REC
  APP -->|"7 · grava as imagens das notas"| REC
  AI <-->|"8 · MCP por stdio"| MCP
  MCP -.->|"9 · lê"| REC
  MCP <-->|"10 · busca por significado,<br/>reunião ao vivo, notas"| HOST
  HOST -->|"11 · prompt por stdin"| AI
  HOST --- OWN
  WK --- OWN
  classDef novo stroke-dasharray:5 3,stroke-width:2px
  classDef existente fill:#eeeeee,stroke:#999999
  class APP,HOST,WK,MCP,OWN novo
  class REC,VP,AI existente
```

1. A UI manda comandos (gravar, parar, renomear falante, editar texto, buscar) e recebe estado, progresso e níveis de áudio. Fechar a janela deixa a UI na bandeja. Se a UI cair, o Host a relança. Se o Host cair, a UI avisa e reconecta.
2. O Host envia ao Worker lotes ao vivo, jobs pós-Stop e pedidos de embedding de busca, e recebe os resultados.
3. O Host é quem escreve na pasta da gravação. Edições feitas na UI passam por ele.
4. O áudio não passa pelo pipe: o Worker lê os arquivos do disco.
5. Os perfis de voz só são gravados com a opção ligada, e são relidos antes de cada escrita.
6. A UI lê os arquivos da gravação para exibir.
7. As imagens das notas são a exceção ao item 3 (ADR-04).
8. A ferramenta de IA inicia o `Witnix.Mcp` e fala com ele por stdio.
9. O MCP lê as gravações direto do disco.
10. O que só o Host sabe ou pode escrever passa por ele, pelo mesmo pipe da UI.
11. O Host executa a ferramenta de IA para os prompts (ADR-20).

A peça que pode cair (Worker, com driver de GPU) está isolada da que não pode cair (Host, com a captura).

### Pipeline de processamento

```mermaid
sequenceDiagram
  autonumber
  participant A as App
  participant H as Host
  participant D as Disco
  participant W as Worker
  A->>H: Gravar
  H->>D: metadata.json provisório, WAV de mic e sistema (flush 5 s)
  loop a cada 10 s, se a transcrição ao vivo estiver ligada
    H->>W: Lote ao vivo (fala assentada até t)
    W->>D: Lê WAV crescendo
    W-->>H: Segmentos
  end
  A->>H: Parar (ou fim de reunião)
  H->>D: Fecha WAV, mixa combined_audio.wav, completa metadata.json
  H->>D: Registra o job em jobs.json
  H->>W: Job: cauda da transcrição + diarização
  W-->>H: Segmentos da cauda
  H->>D: transcript.json (texto sem falantes)
  H-->>A: Texto disponível (o usuário pode editar)
  par Segmentação na CPU
    W->>W: segmentation-3.0 (ONNX Runtime CPU)
  and Embeddings na GPU
    W->>W: WeSpeaker (OpenVINO, GPU)
  end
  W->>W: VBx + PLDA, atribuição por janela
  W-->>H: Falantes, centroides, matches de perfil
  H->>D: Aplica falantes sobre o transcript atual (preserva edições)
  H->>D: speaker_embeddings.json e voice_matches.json, se perfis ligados
  H->>D: Remove o job de jobs.json
  H-->>A: Job concluído
```

- **2:** o `metadata.json` provisório (início, sem fim) marca a gravação em andamento. Na próxima subida do Host, uma gravação sem fim é recuperada.
- **3–6:** com o Whisper ao vivo, ou com o final no motor leve, a transcrição ao vivo deixa só a cauda para depois do Stop. O rascunho descartado não poupa nada (ADR-21).
- **8–10:** o job fica registrado em disco antes de rodar.
- **13–14:** o texto aparece antes da diarização, como no Python.
- **15–16:** segmentação e embeddings em paralelo tornam a diarização 1,7–2x mais rápida.
- **19:** o Host aplica só os falantes sobre o `transcript.json` atual, então as edições feitas durante a diarização ficam. Se os prompts estiverem ligados, é nesse momento que o Host pergunta ou executa (ADR-20).

Depois do Stop sobram a cauda e a diarização, e as duas são mais curtas que no Python. Com a transcrição ao vivo desligada, o job transcreve a gravação inteira.

### Falha do Worker no meio do job

```mermaid
sequenceDiagram
  autonumber
  participant A as App
  participant H as Host
  participant W as Worker
  participant W2 as Worker (novo)
  H->>W: Job (gravação X)
  W--xH: Worker se perde (crash) ou passa do timeout (trava)
  H->>W: Mata o processo, se ainda vivo
  H-->>A: "Continuando na CPU"
  H->>W2: Sobe o Worker e segue o job de onde parou, forçando CPU
  alt Segunda tentativa conclui
    W2-->>H: Resultado
    H-->>A: Job concluído
  else Falha de novo
    H-->>A: Job falhou: áudio preservado, reprocessar manualmente
  end
```

Uma falha de GPU nunca chega à gravação. Uma GPU que trava sempre não derruba o job, porque a segunda tentativa é na CPU. No pior caso, o job falha com o áudio já no disco. Um erro de arquivo (pasta presa, disco cheio, gravação sem áudio) não é falha do Worker: o job falha na hora, com a mensagem do erro.

### Estrutura da solution

```
Witnix/
  src/
    Witnix.Core/              modelos e formatos de arquivo (gravação, transcript, pastas, perfis, configurações, prompts); sem dependência de plataforma
    Witnix.Contracts/         interfaces e DTOs do IPC (StreamJsonRpc)
    Witnix.Inference/         VAD, Whisper (OpenVINO GenAI, whisper.cpp), segmentação, embeddings, VBx/PLDA, MiniLM
    Witnix.Audio/             abstrações de captura, ChunkWriter, mixer, resampler, leitura de MP3
    Witnix.Platform.Windows/  captura (NAudio), player, captura de tela, sinais de reunião, Credential Manager, iniciar com o Windows
    Witnix.Platform.Mac/      os equivalentes no macOS, sobre uma biblioteca nativa em Objective-C: Core Audio, ScreenCaptureKit, Keychain, Lixeira
    Witnix.Host/              executável: sessão, fila de jobs, escritor das pastas, prompts, ciclo de vida
    Witnix.Worker/            executável: inferência
    Witnix.Mcp/               executável: servidor MCP para as ferramentas de IA
    Witnix.App/               executável: UI Avalonia e bandeja
  tests/
    Witnix.App.Tests/         UI, com Avalonia headless
    Witnix.Audio.Tests/       captura, escrita e mixagem
    Witnix.Core.Tests/        modelos e formatos
    Witnix.Host.Tests/        sessão, jobs e Host com Worker
    Witnix.Inference.Tests/   VAD, transcrição e diarização
    Witnix.Mcp.Tests/         ferramentas MCP
    Witnix.Contract.Tests/    lê e grava amostras reais dos formatos do TalkTrack Python
```

```mermaid
flowchart TB
  App[Witnix.App] --> Contracts
  App --> Core
  App --> PL[Platform.Windows ou Platform.Mac]
  Host[Witnix.Host] --> Contracts
  Host --> Audio
  Host --> PL
  Host --> Core
  Worker[Witnix.Worker] --> Contracts
  Worker --> Inference
  Worker --> Audio
  Mcp[Witnix.Mcp] --> Contracts
  Mcp --> Core
  Contracts --> Core
  PL --> Audio
  Inference --> Core
  Audio --> Core
```

O diagrama mostra as referências de código. O App ainda referencia o Host e o Mcp, e o Host referencia o Worker, para os executáveis saírem juntos (`src/Witnix.App/Witnix.App.csproj`, `src/Witnix.Host/Witnix.Host.csproj`).

**Dentro do Host,** o `HostCore` só monta as peças e repassa as chamadas. Cada peça diz no código o que a sua trava protege, e a ordem entre as travas está no topo de `src/Witnix.Host/HostCore.cs`.

| Assunto | Peças (`src/Witnix.Host/`) |
|---|---|
| Gravação | `Recorder` (iniciar, pausar, parar, encerrar), `RecordingSession`, `PendingStops` (paradas que falharam), `RecordingRecovery`, `LiveRuns` (transcrição ao vivo) |
| Reunião | `MeetingDetection` (início, fim, troca e nome), `MeetingMicrophone` e `MeetingMicrophoneLink` (o microfone segue o do Teams), `MeetingPrompts` |
| Biblioteca | `RecordingLibrary` (busca, nomes, edições, notas, tags), `FolderOrganizer`, `RecordingDeletion`, `FolderRemoval`, `RecordingStore` (a trava única de escrita) |
| Processos e estado | `HostStateStore`, `JobQueue` e `JobRunner`, `WorkerSupervisor`, `AppPresence` (conexões do app), `ModelsAndDiagnostics` |

O Core não referencia nada de plataforma. A plataforma é escolhida no build (`WitnixPlatform`, em `Directory.Build.props`). O Host usa o projeto `Platform` para capturar e detectar reuniões. O app o usa para o player, a captura de tela, o atalho global e o início com o sistema.

## 4. Decisões

**ADR-01 · O app roda em três processos: UI, Host de captura e Worker de inferência** [Aceita]

- **Contexto.**
  - O Python roda tudo num processo.
  - O `generate()` do OpenVINO só pode ser interrompido entre lotes de 60 s.
  - Uma trava ou queda do driver de GPU derruba o processo inteiro, inclusive a captura.
  - A inferência chega a 3,1 GB de pico.
- **Decisão.** A UI (Witnix.App), a captura com a sessão (Witnix.Host) e a inferência (Witnix.Worker) são processos separados. O áudio passa pelo disco, e o IPC leva só comandos, estado, níveis e resultados. O servidor MCP é outro processo, fora desse trio (ADR-17).
- **Descartadas.**
  - Processo único: uma queda nativa leva a gravação junto.
  - UI e captura juntas: uma queda da UI leva a gravação.
  - Captura e inferência juntas: junta as duas peças que mais caem.
- **Consequências.**
  - A gravação sobrevive à queda da UI e da GPU.
  - Cancelar um job mata o Worker na hora, e o próximo job paga a recarga dos modelos: 4,4 s na CPU, e na GPU a recompilação usa o cache em disco.
  - São três executáveis e dois canais de IPC, mais o executável do MCP.

**ADR-02 · O Host é dono da gravação e da fila de jobs** [Aceita]

- **Não é um serviço do sistema.** O Host roda como processo do usuário. No Windows, um serviço roda na sessão 0, fora da sessão de áudio do usuário e sem o `HKCU` que dá o sinal de fim de reunião.
- **Ao parar uma gravação,** o Host registra o job em `~/.witnix/jobs.json` e manda o Worker processar.
- **Ao subir,** o Host retoma os jobs registrados. Ele lista as gravações cujo `metadata.json` não tem fim, passa a atender o pipe e só então as recupera, uma por vez. A recuperação junta as faixas dos dois microfones, e uma gravação que falha não impede as outras.

**ADR-03 · O Host sobe com a UI, tem uma instância só e encerra com "Sair"** [Aceita]

- **Instância.** A UI inicia o Host, e um mutex nomeado garante uma instância por usuário. O MCP também pode iniciá-lo (ADR-17).
- **Fechar e sair.** Fechar a janela deixa o app na bandeja. "Sair" pede para parar a gravação em curso e encerra os processos. O Host encerra mesmo que o Stop falhe, e a próxima abertura termina a gravação.
- **Se a UI cair,** o Host a relança, no máximo 3 vezes em 10 min. Ao conectar, o cliente diz se é o app ou uma ferramenta. Só a queda do app provoca o relançamento.
- **Se o Host cair,** a UI limpa o estado de gravação, avisa, inicia o Host e reconecta. A gravação não recomeça sozinha.
- **Atualização.** Uma atualização baixada pelo Velopack só é aplicada sem gravação e sem job em andamento.
- **Worker sob demanda.** O Host sobe o Worker quando precisa dele. Depois de 45 s sem uso, o Worker sai e libera a memória (`src/Witnix.Host/WorkerSupervisor.cs`).
- **Iniciar com o Windows.** É uma opção da instalação pelo Velopack. O app abre na bandeja.

**ADR-04 · O Host é o único que escreve na pasta da gravação, com exceção das imagens das notas** [Aceita]

- **Quem escreve.** O Worker devolve os resultados pelo IPC. As edições da UI e as notas do MCP também passam pelo Host. O Host grava o áudio, `metadata.json`, `transcript.json`, `transcript.txt`, `speaker_names.json`, `notes.txt`, `speaker_embeddings.json`, `voice_matches.json` e `embeddings.dotnet.npz`. O JSON é gravado de forma atômica.
- **Um escritor por vez.** `metadata.json`, a transcrição e os nomes dos falantes são lidos, alterados e gravados sob uma única trava (`src/Witnix.Host/RecordingStore.cs`). Os perfis de voz têm trava própria. Uma correção feita enquanto um job termina não se perde.
- **Exceção: imagens das notas.** O app grava cada captura de tela e cada imagem colada direto em `screenshots/`, num arquivo novo, com nome único, e nunca o reescreve. São PNG, menos a cópia de um arquivo colado, que fica como é (`src/Witnix.App/Screenshots.cs`).
- **Excluir.** O Host manda a pasta, ou só o áudio, para a Lixeira. Quando a Lixeira não aceita, o app pede confirmação antes de apagar de vez (`src/Witnix.Host/RecycleBin.cs`).
- **Ao fim da diarização,** o Host aplica só os falantes sobre o `transcript.json` atual, para preservar edições feitas no meio.
- **Ao começar a gravar,** o Host grava um `metadata.json` provisório, sem fim. Isso identifica a gravação em andamento e permite recuperá-la depois de uma queda.
- **Consequência.** Um Worker que morre não deixa arquivo pela metade, e cada job continua preso à gravação em que nasceu.

**ADR-05 · Jobs seriais, com prioridade para a transcrição ao vivo a cada fronteira de lote** [Aceita]

- **Contexto.** A GPU é uma só, e o OpenVINO não a solta no meio de um lote. Pode haver uma gravação ao vivo enquanto o job da anterior roda.
- **Decisão.**
  - A fila de jobs é do Host e roda um job por vez (transcrever, diarizar, gravar), como no Python.
  - A fila de lotes é do Worker, e nela os lotes ao vivo passam à frente dos lotes do job a cada fronteira de lote.
  - Um lote é um trecho de até 60 s de fala no Whisper, ou 32 janelas no embedding.
  - Se o Worker se perde, os lotes pendentes se perdem. O Host reenvia o job, e a transcrição ao vivo pede outro Worker e segue do último trecho já transcrito. Após 3 falhas seguidas ela para, e o job aproveita o que foi concluído.
- **Descartada.** Pipeline entre jobs (diarizar uma gravação enquanto transcreve outra): duas gravações seguidas na fila são raras, e ele complica a regra de um job por gravação.
- **Consequência.** Um lote ao vivo espera, no máximo, um lote do job em curso. O rascunho do motor leve fica fora dessa fila: não usa a GPU nem espera por ela (ADR-21).

**ADR-06 · Os processos se comunicam por named pipe com StreamJsonRpc, restrito ao usuário atual** [Aceita]

- **O que é.** StreamJsonRpc é a biblioteca de JSON-RPC da Microsoft. As interfaces C# em Witnix.Contracts são o contrato, e eventos levam níveis e progresso.
- **Acesso.**
  - Os dois pipes usam `PipeOptions.CurrentUserOnly`.
  - O Worker só aceita o Host que o criou, por um segredo que o Host gera e passa ao subir o Worker.
- **Versão.** Os executáveis saem no mesmo pacote. Os clientes do Host (app e MCP) informam a versão do contrato ao conectar, e uma versão diferente é recusada.
- **Multiplataforma.** No Linux e no macOS, o named pipe do .NET vira Unix socket.
- **Descartada.** gRPC: um contrato entre linguagens não compra nada entre processos .NET do mesmo pacote, e o servidor exige Kestrel.

**ADR-07 · A UI é Avalonia** [Aceita]

- **Por quê.** A multiplataforma era objetivo posterior na decisão, e só uma UI que já nasce multiplataforma evita reescrever ~8 mil linhas de tela. O macOS veio depois (ADR-18).
- **O que fica isolado.** O código específico de cada sistema fica em `Witnix.Platform.Windows` e `Witnix.Platform.Mac`: captura, player, captura de tela, sinais de reunião e cofre de segredos.
- **Descartadas.**
  - WPF ou WinUI 3: só Windows, e a UI seria reescrita na multiplataforma.
  - WPF agora e Avalonia depois: paga a UI duas vezes.

**ADR-08 · A inferência usa OpenVINO na GPU Intel, com a CPU como fallback no mesmo motor** [Aceita]

Vale para o Windows. O macOS está no ADR-18.

| Etapa | Primário | Fallback |
|---|---|---|
| VAD Silero | ONNX Runtime CPU | — |
| Whisper int8 (large-v3-turbo por padrão) | OpenVINO GenAI GPU | OpenVINO GenAI CPU |
| Segmentação 3.0 | ONNX Runtime CPU | — |
| Embeddings WeSpeaker | OpenVINO C API GPU | OpenVINO C API CPU |

- **Um OpenVINO só.** Whisper e embedder usam o mesmo runtime OpenVINO 2026.4.1, o embedder pela C API, que lê o ONNX direto. O pacote do ONNX Runtime com OpenVINO traz outra versão (2025.4.1) do mesmo `openvino.dll`, e as duas não convivem num processo. O ONNX Runtime fica para os modelos de CPU (VAD e segmentação) e, numa NVIDIA, para o embedder pelo DirectML (ADR-16).
- **Quando cai para a CPU.** Uma falha da GPU ao carregar ou no meio do job faz o Worker usar a CPU.
- **Velocidade na CPU.** A medição foi numa reunião de 15 min: o fallback leva 265 s, contra 700 s do faster-whisper usado hoje pelo Python. O texto fica mais próximo do texto da GPU.
- **Mesmo motor, diferente do Python.** O Python troca de motor porque a falha comum lá é pacote ausente ou driver. No .NET, o OpenVINO vai dentro do instalador, e o plugin de CPU não usa o driver da GPU.
- **Modelo.** O usuário escolhe o modelo Whisper nas configurações (`src/Witnix.Core/Settings/WhisperModels.cs`).
- **Transcrição ao vivo.** O usuário a liga a cada reunião. No Windows, o recomendado é um rascunho do motor leve, que não usa a GPU (ADR-21). O Whisper ao vivo continua como opção, na GPU ou na CPU, e é o de quem atualiza o app.
- **Sem GPU.** O Whisper deixa de ser o único motor: ver ADR-21.
- **NVIDIA.** Ver ADR-16. O "GPU" do OpenVINO é sempre uma GPU Intel: o plugin de GPU também lista GPUs de outros fabricantes via OpenCL (uma NVIDIA aparece como `GPU.1`), e o app não roda OpenVINO nelas.

**ADR-09 · Os modelos de diarização vêm de fontes públicas, baixados no primeiro uso** [Aceita · a confirmar]

- **No instalador:** só o VAD Silero (MIT, 2 MB).
- **Baixados no primeiro uso, com retomada e verificação de hash:**
  - o modelo Whisper escolhido, do Hugging Face, em revisão fixa (o padrão é o large-v3-turbo int8, ~800 MB);
  - segmentação 3.0 em ONNX, do release do projeto sherpa-onnx (MIT, CNRS);
  - embedder de voz montado do WeSpeaker `voxceleb_resnet34_LM` público (CC-BY-4.0). Um script do build gera o modelo, que é publicado nos releases do Witnix com atribuição;
  - PLDA do community-1, do Hugging Face com o token do usuário, transformado em .NET;
  - MiniLM, para a busca semântica, no primeiro uso da busca.
- **Sem token, ou se o PLDA não baixar,** a diarização simples (Você e Remoto) assume.
- **Consequências.** O instalador não leva nenhum peso de modelo gated. Um THIRD-PARTY-NOTICES lista os modelos e a atribuição exigida pela CC-BY.
- **Descartada.** Baixar os pesos PyTorch com o token e injetá-los num grafo ONNX próprio: exigiria ler checkpoint PyTorch em .NET, sem ganho de qualidade.
- **A confirmar:** as licenças da segmentação e do PLDA, conferidas pelo autor nos model cards.
- **Se não se confirmar:** a peça em questão passa a ser baixada do Hugging Face com o token.

**ADR-10 · Gravações e perfis de voz são lidos e gravados no lugar, nos formatos do Python** [Aceita]

- **Mesma pasta de gravações e mesmo `~/.talktrack/voice_profiles.json`.**
- **Como o JSON é tratado.**
  - É lido como `JsonNode`, para preservar campos que o .NET não conhece.
  - A escrita é atômica, e os perfis são relidos antes de gravar.
- **Perfis de voz.**
  - São opt-in, como no Python.
  - O formato é uma contribuição por gravação e falante.
  - O `model` é `pyannote/speaker-diarization-community-1`.
- **Busca semântica.** O cache fica em `embeddings.dotnet.npz`, separado do `embeddings.npz` do Python. Assim os dois apps não invalidam o cache um do outro, e não é preciso provar equivalência numérica com o sentence-transformers.
- **Os dois apps não rodam ao mesmo tempo.** O app Python tomaria uma gravação .NET em andamento por órfã.
- **Consequência.** Os formatos do Python passam a ser contrato, cobertos por testes com amostras reais.

**ADR-11 · A configuração é importada uma vez para um arquivo próprio** [Aceita]

- **Importação.** Na primeira execução, o app lê `~/.talktrack/settings.json` e grava `~/.witnix/settings.json`, apontando para a mesma pasta de gravações. Sem o arquivo do Python, a pasta padrão é `~/Witnix/recordings`.
- **Ficam para trás:**
  - as chaves de IA, porque o Witnix não chama APIs de IA (ADR-20);
  - os valores sem equivalente no .NET, como a opção de transcrição ao vivo.
- **Consequência.** Os dois apps nunca escrevem o mesmo arquivo de configuração. Isso importa porque o Python regrava o arquivo inteiro a cada mudança.

**ADR-12 · O token fica no cofre de segredos do sistema** [Aceita]

- **Como.** A interface `ISecretStore` guarda o token do Hugging Face no Windows Credential Manager ou no Keychain do macOS.
- **Origem.** O token é importado do `settings.json` na primeira execução.
- **Regra.** O app .NET nunca grava segredo em texto puro.

**ADR-13 · No Windows, distribuição por Velopack, self-contained, com atualização pelo GitHub Releases** [Aceita]

- **O que é o Velopack.** Gera um `Setup.exe` que instala por usuário em `%LocalAppData%`, sem admin, e aplica atualizações delta a partir dos releases do GitHub.
- **O que vai no pacote.** O .NET embutido, mais as DLLs do OpenVINO. A UI e o MCP são publicados com NativeAOT (`build/pack.ps1`).
- **Store.** Os mesmos arquivos também viram um pacote MSIX para a Microsoft Store, que o assina e atualiza (`build/pack-msix.ps1`). Com os segredos `STORE_*` configurados, cada versão estável é enviada para certificação por `.github/workflows/store.yml`, com as novidades de `build/msix/whats-new`.
- **winget.** O release também é publicado no winget (`.github/workflows/release.yml`).
- **Descartadas.**
  - MSIX como único instalador: exige certificado ou Store, e virtualiza parte do registro e do sistema de arquivos.
  - Zip: sem atualização.
- **Consequências.**
  - Sem assinatura de código, o SmartScreen avisa no primeiro download do `Setup.exe`.
  - Voltar de versão é instalar o release anterior.

**ADR-14 · Repositório novo, que credita o TalkTrack original** [Aceita]

- **Por que repositório novo, e não fork.** A stack é outra e não haverá merge de volta.
- **Crédito.**
  - O README declara que é um port do TalkTrack.
  - O `LICENSE` MIT mantém o copyright do original junto do autor do port, porque partes são derivadas (`plan_batches`, `TimeMap`, VBx, perfis de voz).
- **Nome "Witnix"** [Aceita · a confirmar]: a confirmar com o mantenedor do TalkTrack antes do release público.

**ADR-15 · A captura usa NAudio.Wasapi** [Aceita]

- **Decisão.** Microfone, loopback do dispositivo e loopback por processo usam o `WasapiRecorder` do NAudio 3, em Witnix.Platform.Windows, em vez de portar o COM do Python.
- **Formato.** O engine do Windows entrega float32 mono na taxa do dispositivo; a reamostragem para 16 kHz é feita pelo app, com estado entre blocos.
- **Prioridades.** Thread de captura em MMCSS "Pro Audio", Host com prioridade acima do normal e Worker abaixo do normal. A segmentação na CPU não compete com a captura.
- **Loopback em silêncio.** O WASAPI não entrega pacotes quando nada toca; as lacunas são preenchidas com silêncio pelo relógio, e a trilha do sistema mantém a linha do tempo da gravação.

**ADR-16 · Numa GPU NVIDIA, o Whisper roda no whisper.cpp com CUDA (baixado no primeiro uso) e o embedder no ONNX Runtime com DirectML** [Aceita]

| Etapa | GPU NVIDIA | Fallback |
|---|---|---|
| Whisper large-v3-turbo (ggml f16) | whisper.cpp CUDA 13 (Whisper.net) | OpenVINO GenAI CPU (ADR-08) |
| Embeddings WeSpeaker (mesmo ONNX) | ONNX Runtime com DirectML na NVIDIA | OpenVINO CPU |
| VAD, segmentação | ONNX Runtime CPU (DirectML não acelera a segmentação, uma LSTM: 10,0 s contra 11,1 s por 1024 janelas) | — |

- **Escolha.** "Automático" usa a NVIDIA quando o driver aceita CUDA 13 (NVML: `nvmlSystemGetCudaDriverVersion` ≥ 13.0) e a GPU é Turing ou mais nova (compute capability 7.5); senão segue o ADR-08. Também pode ser escolhida à mão ("GPU NVIDIA (CUDA)").
- **Nada no instalador.** O runtime CUDA do whisper.cpp (pacote NuGet Whisper.net.Runtime.Cuda.Windows, ~140 MB) e o cuBLAS (arquivo redistribuível da NVIDIA, ~430 MB) são baixados no primeiro uso para `~/.witnix/runtimes`, com SHA-256 fixo, e só as DLLs ficam. O modelo ggml (~1,6 GB) vem do repositório do whisper.cpp no Hugging Face, numa revisão fixa. Quem tem só GPU Intel não paga nada disso.
- **Mesmo pipeline.** VAD, lotes de 60 s e mapeamento de tempo são os mesmos; só o `generate()` muda (`IWhisperEngine`).
- **Medido** (RTX 5070 Laptop, Core Ultra 7 255HX, reunião real em português): 15 min em ~20 s, contra 129 s na GPU Intel da máquina de referência; a reunião inteira, de 112 min, em 76 s. Em 15 min, o texto difere 3,6% da GPU Intel, quase tudo em muletas ("tá", "aí", "né"), contrações ("pra"/"para") e grafia de nomes; o mesmo OpenVINO em outra máquina difere 0,9%. O ggml q8_0 é ~25% mais rápido, mas difere 4,7%, por isso fica o f16.
- **Embeddings.** O OpenVINO não roda em NVIDIA, então o mesmo ONNX roda no ONNX Runtime com DirectML (pacote Microsoft.ML.OnnxRuntime.DirectML no lugar do de CPU, +18 MB do `DirectML.dll`; nada baixado). O adaptador é achado pelo fabricante no DXGI, porque a ordem muda conforme a tela ligada. O DirectML está só em manutenção (o sucessor é o Windows ML), mas serve para um ResNet34 de forma estável. O ONNX Runtime com CUDA exigiria cuDNN 9 e CUDA 12, mais de 1 GB, e não se paga. Rodar o OpenVINO pelo OpenCL da NVIDIA (ele aceita) não foi validado.
- **Medido no embedder** (mesma reunião de 112 min, diarização inteira): CPU 560 s, GPU Intel integrada 304 s, NVIDIA 163 s. Contra a CPU: 100,00% dos quadros iguais e cosseno 1,000000 entre os centroides; contra a GPU Intel: 99,99% e cosseno ≥ 0,99999. Por lote de 32 janelas, o embedder leva 150 ms na NVIDIA, contra 208 ms do fbank na CPU. Nos 163 s, 82 s são segmentação + embeddings, limitados pela segmentação na CPU, e 75 s são o agrupamento (AHC + VBx), que é só CPU: os próximos ganhos estão aí, não na GPU.
- **Agrupamento otimizado (2026-12-04):** o VBx passou a usar matrizes planas, laços SIMD e linhas em paralelo, e o AHC atualiza as distâncias com a fórmula de Lance-Williams do próprio scipy, em vez de recalcular os centroides. Nos mesmos 4812 embeddings da reunião de 112 min, o agrupamento caiu de 43,6 s para 2,0 s (AHC: 6,8 s → 1,4 s). A saída é idêntica bit a bit: os mesmos 367 grupos do AHC e os mesmos 14 centroides. `VbxTests` compara com a implementação anterior. Diarização inteira da reunião de 112 min depois da otimização, com a máquina livre: NVIDIA 88,5 s (era 163 s), GPU Intel integrada 157,4 s (era 304 s), CPU 451 s (era 560 s). Turnos e centroides são iguais aos de antes nos três dispositivos. O agrupamento agora leva ~3 s, e quase todo o tempo restante é a segmentação na CPU, mais o embedder quando ele roda na CPU.
- **Segmentação otimizada (2026-12-05):**
  - **Várias sessões pequenas:** 5 sessões do ONNX Runtime com 4 threads cada e lotes de 8 janelas, no lugar de 1 sessão com 10 threads e lotes de 32. A LSTM da rede é sequencial no tempo e aproveita mal threads extras (no perfil: LSTM 41%, conv do SincNet ~25%). Em 2560 janelas: 159 contra 103 janelas/s, saída idêntica e pico de memória igual. As variantes mais rápidas (20 sessões de 1 thread) custavam de 2 a 11 GB a mais, por causa das ativações do SincNet (164 MB por lote de 32).
  - **Fbank calculado uma vez por quadro:** janelas de 10 s a cada 1 s recalculavam cada quadro 10 vezes. Agora o lote calcula os quadros uma vez e cada janela só refaz a própria normalização, com os mesmos números (`FbankTests`).
  - **Todas as sessões só quando o embedder está na NVIDIA:** nos outros casos usa metade (as mesmas 8–10 threads de antes). Na GPU Intel, que divide energia e memória com a CPU, a segmentação usando todos os núcleos deixava o embedder ~8% mais lento.
  - **Medido na reunião de 112 min:** NVIDIA 41 s (era 88,5 s), GPU Intel integrada 146–150 s (era 147–152 s na mesma sessão de medição) e CPU 437 s (era 451 s). Turnos e centroides iguais nos três; pico de memória do worker 2,8 GB na NVIDIA (era 3,1 GB) e 6,1 GB na GPU Intel (era 5,9 GB).
  - **Gargalos que restam:** o embedder na GPU Intel (~0,7 s por lote de 32) e na CPU. Na segmentação, o OpenVINO na CPU chegou a 131–158 janelas/s, sem vantagem sobre as sessões paralelas e sem saída idêntica; na GPU Intel ele mudou 0,4% dos quadros. Os dois foram descartados.
- **Falhas.** A NVIDIA que não carrega (driver antigo, sem memória) cai para o OpenVINO na CPU, cujo modelo só é baixado nesse momento. Um erro de CUDA no meio do job derruba o Worker, e o Host refaz o job na CPU (ADR-01).
- **Descartadas.**
  - Vulkan do whisper.cpp: dispensa o cuBLAS e roda em qualquer GPU, mas o pedido era o caminho otimizado para NVIDIA (CUDA); não foi medido.
  - CUDA dentro do instalador: +600 MB para todos.
  - Exigir o CUDA Toolkit instalado: ~3 GB e um passo manual.

**ADR-17 · As ferramentas de IA acessam as gravações por um servidor MCP próprio** [Aceita]

- **Decisão.** O `Witnix.Mcp` é um executável separado, que a ferramenta de IA inicia e com quem fala por stdio. O app o registra nas ferramentas em Configurações > Integrações (MCP).
- **Leitura.** Ele lê as pastas de gravação direto do disco: lista, lê transcrições e notas, e busca por texto. Cada gravação aparece com a sua pasta virtual.
- **Pelo Host.** A busca por significado, a reunião em andamento e o `add_notes` passam pelo Host, porque só ele sabe o que está sendo gravado e só ele escreve (ADR-04). Se o Host não está rodando, a busca e as notas o iniciam. No macOS, o MCP abre o app, para o Host não herdar as permissões da ferramenta de IA.
- **Limites.** Só duas ações mudam algo: `add_notes`, que acrescenta sem alterar o que existe, e ligar a transcrição ao vivo. Transcrições e áudio nunca mudam.
- **Fontes:** `src/Witnix.Mcp/`, `src/Witnix.Core/Integrations/McpClients.cs`.

**ADR-18 · O macOS usa o mesmo código, com um projeto de plataforma próprio** [Aceita]

- **Decisão.** O alvo é Apple silicon com macOS 14.4 ou mais novo. A UI, o Host, o Worker e o MCP são os mesmos. O `Witnix.Platform.Mac` tem os mesmos tipos do projeto Windows, e o build escolhe um deles.
- **Por que 14.4.** O som do sistema é capturado por process taps do Core Audio.
- **Inferência.** O Whisper roda no whisper.cpp, na GPU com Metal ou na CPU. O embedder roda no ONNX Runtime, com CoreML ou na CPU.
- **Sistema.** O token vai para o Keychain e a exclusão, para a Lixeira.
- **Distribuição.** `build/pack-mac.sh` gera o `Witnix.app` e um `.dmg`. Assinar e notarizar dependem de um certificado Developer ID. O app não se atualiza sozinho.
- **Fontes:** `src/Witnix.Platform.Mac/`, `src/Witnix.Inference/Apple/`, `Directory.Build.props`.

**ADR-19 · As pastas são virtuais** [Aceita]

- **Decisão.** A chave `folder` do `metadata.json` diz onde cada gravação mora. O `folders.json`, na raiz das gravações, só registra as pastas que existem, inclusive as vazias. Nada muda de lugar no disco. São no máximo 3 níveis.
- **Renomear e mover.** Não são atômicos. O caminho novo entra no `folders.json` antes, e o antigo sai só se todas as gravações mudaram. Repetir a operação completa o que faltou.
- **Excluir uma pasta** não exclui gravação: o conteúdo sobe um nível.
- **Descartada.** Um mapa central no `folders.json`: um arquivo corrompido ou em conflito de sincronização perderia a organização inteira, e a gravação copiada para outro lugar perderia a pasta.
- **Consequência.** O formato fica em disco, ao lado dos arquivos que o TalkTrack também lê.
- **Fontes:** `src/Witnix.Core/Recordings/FolderPath.cs`, `src/Witnix.Host/FolderOrganizer.cs`, `docs/specs/redesign/tecnico.md` (D1).

**ADR-20 · Os prompts rodam numa ferramenta de IA do usuário, sem ferramentas** [Aceita]

- **Decisão.** O usuário guarda prompts. Quando a transcrição e os falantes ficam prontos, o Host executa um deles, pergunta ou não faz nada. O padrão é não fazer nada. O usuário também pode rodar um prompt numa reunião antiga.
- **Como.** O Host executa a linha de comando da ferramenta, manda transcrição e notas por stdin e acrescenta a saída às notas. Há uma execução por vez, cancelável, com limite de 10 min, fora da fila de transcrição.
- **Segurança.** A ferramenta roda sem ferramentas e sem servidores MCP. A transcrição contém falas de terceiros e não pode virar comando.
- **Ferramentas.** Só o Claude Code. A documentação do Codex CLI e do Gemini CLI não garante a execução sem ferramentas.
- **Privacidade.** Com a opção ligada, o texto vai para o serviço da ferramenta. O áudio não é enviado.
- **Fontes:** `src/Witnix.Host/MeetingPrompts.cs`, `src/Witnix.Core/Ai/`, `docs/specs/21-prompt-pos-reuniao.md`.

**ADR-21 · Sem GPU, a transcrição pode usar um motor leve (TinyASR) na CPU, com o usuário no controle** [Aceita]

Vale para o Windows. No macOS toda GPU da Apple roda o Whisper, e a opção não aparece.

- **Contexto.** Sem GPU, o Whisper leva de 6 a 18 min por hora de reunião (medido em dois notebooks), e quem quer velocidade só tinha o Whisper small, que erra mais.
- **Decisão.**
  - A tela oferece **Automático**, **Melhor qualidade** (Whisper) e **Leve** (TinyASR). Automático usa o Whisper onde há GPU (NVIDIA do ADR-16 ou Intel do ADR-08) e o Leve onde não há. AMD, NVIDIA antiga e "Processar em: CPU" contam como sem GPU.
  - Sair do recomendado é permitido: a tela escreve a consequência e volta com um clique. Nenhuma escolha é bloqueada, e uma falha da GPU continua indo para o Whisper na CPU, não para o Leve.
  - Atualizar o app não troca o motor de ninguém: sem a chave nova em `settings.json` vale "Melhor qualidade", e só uma instalação nova começa em Automático.
  - Uma regra pura no Core (`LightEngine.Resolve`) decide, usada pelo Worker, que é quem conhece as GPUs. Um idioma fora de pt, en, es, it, fr e de dá Whisper.
  - O TinyASR recebe os lotes do VAD do Witnix, como o Whisper. A biblioteca é compilada de um commit fixo (`build/build-tinyasr.ps1`), e os modelos têm revisão e SHA-256 fixos, baixados de `TelegramMessenger/TinyASR` no Hugging Face: ~32 MB para um idioma, ~68 MB para detectar.
  - Uma reunião feita no Leve pode ser refeita com "Transcrever de novo com melhor qualidade".
- **Durante a reunião.** O texto ao vivo, ligado por reunião, é por padrão um **rascunho** do TinyASR, na CPU. Depois de parar vale a escolha de qualidade:
  - **Final no Whisper:** o rascunho é descartado e a gravação é transcrita do começo. Os dois textos nunca se misturam. O rascunho só some da tela depois que o final está salvo.
  - **Final no Leve:** o rascunho é o texto, e falta só o trecho do fim. "Whisper ao vivo" não é oferecido.
  - **Whisper ao vivo** continua disponível com o final no Whisper, e o texto dele fica, como antes. Sem a chave `Transcription.LiveEngine` vale ele: atualizar o app não troca o motor que cada um já usa. Só instalação nova começa no rascunho.
  - **Sem texto final** (falha, cancelamento, transcrição automática desligada ou gravação curta), o rascunho é salvo no `transcript.json` com a marca `draft_from` no metadata. Ele aparece como "Rascunho", não é editável, e prompts, falantes e perfis de voz o ignoram até o texto final.
  - **Idioma em "Detectar":** o rascunho começa no idioma da última reunião e o confere com 5, 10, 20, 60, 120 e 180 s de fala. Se for outro, é refeito do começo nele.
- **Por que o ao vivo mudou.** O Whisper ao vivo segura a GPU e os modelos a reunião inteira, e o texto que fica difere em 6,9% das palavras de uma transcrição do arquivo inteiro. O rascunho gasta cerca de 5% de um núcleo da CPU e não muda o texto final. Para aparecer logo, o motor leve corta a fala em trechos de até 20 s: isso quase não custa qualidade (17,3% de diferença para o árbitro, contra 16,9% com lotes de até 60 s; a cada 10 s já custa, 18,3%).
- **Medido** (5 min de cada uma de 14 reuniões em português; o árbitro é o Parakeet, não há transcrição humana):

| | Difere do árbitro | Trechos perdidos | Termos em inglês | Velocidade na CPU |
|---|---|---|---|---|
| Whisper turbo | 16,7% | 2 | 71 | 10x |
| TinyASR | 16,9% | 11 | 28 | 75x |
| Whisper small (6 reuniões; TinyASR nas mesmas: 17,5%) | 24,6% | — | — | 9 a 10x |

- **O rascunho ao vivo, medido nos próprios passos ao vivo do app** (os mesmos 14 trechos de 5 min): difere 17,8% do árbitro (o arquivo inteiro, 16,9%), o texto aparece na tela em 18 s na mediana e 35,7 s no pior caso, e usa 3,6% de um núcleo da CPU.
- **Leitura dos números.** Os 11 termos contados foram escolhidos entre os que o TinyASR errava, então a diferença média é menor. A média geral empata, mas o TinyASR perde trechos e jargão: por isso nunca é o recomendado onde há GPU.
- **Descartadas.**
  - Recomendar o Leve em todos os computadores: perde trechos e termos em inglês.
  - Recomendar o Whisper small sem GPU: erra mais que o TinyASR e é ~8 vezes mais lento.
  - O modo arquivo do próprio TinyASR: perde fala depois de pausas (issue 107 do projeto) e foi pior nas medições (18,0%).
  - Cair para o Leve quando a GPU falha: o usuário não pediu um texto com mais erros.
- **Consequências.**
  - Uma segunda biblioteca nativa e um segundo VAD (`silero_vad_tinyasr.onnx`) no instalador do Windows, e o build passa a exigir Rust.
  - Se a biblioteca não carregar (CPU antiga, antivírus) ou derrubar o Worker, a transcrição segue no Whisper e o app avisa. O rascunho ao vivo é a exceção: sem certeza do idioma ele continua no idioma em que começou, e é descartado no fim.
  - A primeira versão com o TinyASR não sai antes de 2027-01-12: a licença Apache 2.0 é de 2026-12-29, e o projeto só adota versões com duas semanas.
- **Fontes:** `src/Witnix.Inference/Tiny/`, `src/Witnix.Core/Settings/TranscriptionEngine.cs`, `docs/specs/44-transcricao-leve.md`, `docs/specs/45-rascunho-ao-vivo.md`.

## 5. Impacto

| Repositório | O que muda | Quem implementa | Tamanho | Migração |
|---|---|---|---|---|
| Witnix (novo) | Todo o app: a solution acima, CI e instaladores | autor | G (estimativa inicial: UI ~45%, Host e captura ~25%, Worker ~15% vindo da PoC, Core e formatos ~15%) | importa a configuração e o token na primeira execução |
| talktrack-dotnet-poc | O código de inferência migra para Witnix.Inference. A exportação do embedder gated não vai junto | autor | P | — |
| TalkTrack (Python) | Nada muda. Continua lendo e gravando os mesmos arquivos | — | — | — |

## 6. Operação e falhas

- **Logs.**
  - O app e o Host gravam um arquivo por dia em `~/.witnix/logs`. O Host apaga os que têm mais de 14 dias.
  - O Host registra o início, o fim e a falha de cada job.
  - Os logs não levam texto de reunião nem nomes de falantes.
- **O Worker cai ou trava.**
  - O Host percebe que perdeu o Worker, ou que ele ficou tempo demais sem avançar. O limite acompanha o computador (`WorkerWatch`): 10 min antes do primeiro lote; depois, 6 vezes o lote mais lento, entre 5 e 20 min; na CPU, 20 min. O tempo em suspensão não conta.
  - Ele mata o processo, sobe outro e segue o job uma vez, de onde parou, forçando a CPU (ou, se era o motor leve que transcrevia, com o Whisper no dispositivo escolhido, ADR-21): os lotes já transcritos ficam, e com o texto salvo só os falantes são refeitos.
  - O log diz a etapa, o dispositivo, a duração dos lotes e, a cada minuto de silêncio, quanto de CPU e memória o Worker usou: é o que separa um Worker lento de um travado.
  - Se falhar de novo, o job é marcado como falho, o áudio fica preservado e o usuário pode reprocessar.
  - Erro de arquivo não gera nova tentativa: o job falha na hora.
- **A transcrição ao vivo perde o Worker:** ela pede outro e segue do último trecho transcrito (ADR-05). Após 3 perdas seguidas, ou outro erro, ela para, e o job transcreve só o que faltou.
- **A GPU falha:** o Worker usa a CPU (ADR-08, ADR-16) e registra a troca.
- **O disco recusa o áudio:** a escrita é repetida a cada 2 s, com até 5 min de áudio guardados em memória por faixa, e a tela avisa. Passado o limite, a faixa para onde estava. As outras continuam.
- **O som do sistema para (Windows):** o Host reabre a captura, como faz com o microfone, e avisa enquanto ela não volta.
- **O Teams precisa do microfone primeiro.** Numa gravação automática do Teams, o Host começa pelo som do sistema. Ele só abre o microfone que o Teams já usa há 3 s, e o fecha quando o Teams o solta. A lacuna vira silêncio, com as faixas alinhadas.
- **Mudo no Teams (Windows):** a voz não é gravada. O Host lê o botão de microfone da janela da chamada, sem clicar em nada. Quando não consegue ler, grava. O botão do Witnix liga a voz mesmo assim. O nome do botão ainda não foi conferido numa reunião real.
- **O computador suspende:** o tempo suspenso é tratado como pausa. Não entra no áudio nem na duração.
- **A UI cai:** o Host continua gravando e relança a UI.
- **O Host cai.**
  - A UI percebe, avisa e reconecta (ADR-03).
  - Os WAV ficam no disco até o último flush (5 s).
  - Na próxima subida, a gravação com `metadata.json` sem fim é recuperada, e os jobs de `jobs.json` são retomados.
- **Cancelar um job:** mata o Worker na hora (ADR-01).
- **Download de modelo.** O download retoma de onde parou e confere o hash. Com o Hugging Face fora do ar, uma mensagem clara aparece e a gravação continua possível. Sem diarização completa, a simples assume.
- **Versões.** Os executáveis saem no mesmo pacote, e o Host recusa um cliente com outra versão do contrato. Atualizações só se aplicam sem gravação e sem job (ADR-03).
- **Rollback.** Basta instalar o release anterior. O app Python continua funcionando a qualquer momento, sem enxergar as pastas.

## 7. Riscos e pendências

**Riscos**

| Risco | Probabilidade · impacto | Mitigação | Dono |
|---|---|---|---|
| A captura por processo repete os bugs de bring-up do Python | baixa · alto | NAudio já implementa; invariantes do Python como testes | autor |
| Uma mudança de formato no TalkTrack Python quebra a leitura no lugar | média · médio | testes de contrato com amostras reais; campos desconhecidos preservados | autor |
| O usuário abre os dois apps ao mesmo tempo e o Python toma uma gravação .NET em andamento por órfã, ou perde uma atualização de perfil de voz | baixa · médio | README do projeto orienta; `metadata.json` provisório evita a recuperação falsa (o Python só recupera pastas sem `metadata.json`) | autor |
| Antivírus corporativo barra executável novo sem assinatura (o Bitdefender Endpoint Security negou a execução do App e do Host publicados, com o AppLocker liberando) | alta em máquina corporativa · alto | assinatura de código; até lá, exclusão pedida ao TI | autor |
| O IPC traz novos modos de falha (pipe caído, versões diferentes) | média · baixo | mesmo pacote para os executáveis; troca de versão; o Host reinicia o Worker e a UI reconecta ao Host | autor |

**Pendências**

| O que falta | O que bloqueia | Quem resolve | Quando |
|---|---|---|---|
| Conferir as licenças da segmentação (sherpa-onnx, CNRS) e do PLDA do community-1 | confirmação da ADR-09 | autor | sem data |
| Avisar o mantenedor do TalkTrack e confirmar o nome Witnix | nome na ADR-14 | autor | sem data |
| Assinar o código. O workflow de release já prevê o SignPath, desligado até haver certificado. Em máquina corporativa, sem assinatura o antivírus pode barrar o app | instalação sem aviso, sobretudo em empresas | autor | sem data |

## 8. Entrega

As ondas abaixo foram o plano até a v1. Os itens seguintes estão em `docs/specs/plan.md`.

| Onda | Entrega | Destrava |
|---|---|---|
| 0 · Fundação | Solution, contratos de IPC com acesso restrito, leitores e escritores dos formatos com testes de contrato, CI, instalador vazio | todas as outras |
| 1 · O básico | **Host:** microfone, loopback do dispositivo, ChunkWriter, mix, `metadata.json` provisório, fila de jobs persistida, ciclo de vida. **Worker:** VAD, transcrição, diarização completa e simples, perfis. **UI:** gravar, parar, lista, transcrição com tocar trecho e edição, nomear falantes, configurações, setup do token. Mais a leitura de MP3 | uso diário no lugar do Python |
| 2 · Paridade de uso | Transcrição ao vivo, fim de reunião, bandeja, medidores e waveform, segundo microfone, mute e ganho, aviso de captura silenciosa, captura por app | v1 completa no gravar e transcrever |
| 3 · v1 | Busca semântica, localizar e substituir, desfazer, notas, exportar TXT, renomear e excluir em lote, gerenciar perfis, status do sistema, THIRD-PARTY-NOTICES, empacotamento final | release público |
| Depois | Entregue: MCP, prompts com ferramenta de IA, gravação automática, escolha de modelo, NVIDIA, macOS e pastas. Fora: chat com IA, parada por silêncio, exportar SRT e JSON, gerar MP3, Linux e pipeline entre jobs | — |

- **Ordem da captura por app.** Fica na onda 2: é a parte mais frágil, e as reuniões do Teams dependem do loopback do dispositivo, que entra na onda 1.
- **Pré-requisitos.**
  - Token do Hugging Face com os termos do community-1 aceitos, para a diarização completa.
  - Uma GPU é opcional: Intel, NVIDIA ou Apple aceleram a transcrição.
- **Convivência.** Os dois apps ficam instalados durante toda a transição, um aberto por vez. Voltar ao Python não exige migração.

## 9. Vocabulário

- **Diarização:** separar o áudio por falante ("quem falou quando").
- **Diarização simples:** separa "Você" (microfone) de "Remoto" (sistema), sem modelo.
- **VAD:** detecção de voz. Corta o silêncio antes do Whisper, que inventa texto sobre silêncio.
- **Fala assentada:** trecho de fala que terminou há pelo menos 3 s, e que por isso não muda mais.
- **Cauda:** o trecho final da gravação que a transcrição ao vivo ainda não processou no Stop.
- **Lote:** a unidade de trabalho da GPU: até 60 s de fala no Whisper, ou 32 janelas de 10 s no embedding. A fronteira de lote é o único ponto em que outro trabalho pode entrar na GPU.
- **MCP:** Model Context Protocol, o protocolo pelo qual uma ferramenta de IA usa as funções de um programa.
- **Pasta virtual:** uma pasta que existe só no Witnix. O arquivo não muda de lugar no disco.
- **fbank:** as características de áudio (bancos de filtros na escala mel) que entram na rede de voz.
- **VBx e PLDA:** o método de agrupamento de falantes do pyannote community-1. O PLDA é a transformação estatística aplicada aos embeddings antes do agrupamento.
- **Embedding de voz:** vetor de 256 números que representa a voz de um falante. O perfil de voz é a média dos embeddings das gravações em que o usuário nomeou a pessoa.
- **Self-contained e trimming:** o app leva o próprio runtime .NET. O trimming remove do pacote o código do runtime que o app não usa.
- **Ondas:** as etapas de entrega da seção 8.
