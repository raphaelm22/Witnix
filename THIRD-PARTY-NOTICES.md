# Third-party notices

Witnix uses the software and models below. Models are downloaded on first use unless noted; none of the gated pyannote weights is redistributed.

## Derived work

| Project | License | Use |
|---|---|---|
| [TalkTrack](https://github.com/ObscureAintSecure/TalkTrack), Copyright (c) 2026 ObscureAintSecure | MIT | Design, file formats and algorithms ported from its Python source (batch planning, time mapping, voice-profile matching, live transcription, meeting-end detection, diarization pipeline) |

## Models

| Model | License | How it is obtained |
|---|---|---|
| [Silero VAD](https://github.com/snakers4/silero-vad) v6 | MIT | Shipped in the installer |
| [Silero VAD](https://github.com/snakers4/silero-vad), a second copy as TinyASR reads it (`src/Witnix.Worker/Assets/silero_vad_tinyasr.onnx`) | MIT | Shipped in the Windows installer |
| [TinyASR](https://github.com/dkaraush/tinyasr) language packs and language detector ([TelegramMessenger/TinyASR](https://huggingface.co/TelegramMessenger/TinyASR)), trained on [YODAS](https://huggingface.co/datasets/espnet/yodas) v3 (CC BY 3.0) | Apache-2.0 | Downloaded from Hugging Face, only to transcribe with the light engine |
| [OpenVINO/whisper-large-v3-turbo-int8-ov](https://huggingface.co/OpenVINO/whisper-large-v3-turbo-int8-ov), from OpenAI Whisper | MIT | Downloaded from Hugging Face |
| [pyannote/segmentation-3.0](https://huggingface.co/pyannote/segmentation-3.0), Copyright (c) 2022 CNRS, ONNX conversion by [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) ([csukuangfj/sherpa-onnx-pyannote-segmentation-3-0](https://huggingface.co/csukuangfj/sherpa-onnx-pyannote-segmentation-3-0)) | MIT | Downloaded from Hugging Face |
| [WeSpeaker](https://github.com/wenet-e2e/wespeaker) voxceleb_resnet34_LM | CC-BY-4.0 | Speaker embedder built from it (pyannote's weighted statistics pooling on the public model's trunk), downloaded from the Witnix releases. Attribution: H. Wang et al., "Wespeaker: A research and production oriented speaker embedding learning toolkit", ICASSP 2023 |
| [pyannote/speaker-diarization-community-1](https://huggingface.co/pyannote/speaker-diarization-community-1) PLDA | see the model card (gated) | Downloaded with the user's own Hugging Face token |
| [sentence-transformers/all-MiniLM-L6-v2](https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2) | Apache-2.0 | Downloaded on the first semantic search |
| [ggerganov/whisper.cpp](https://huggingface.co/ggerganov/whisper.cpp) `ggml-large-v3-turbo.bin`, from OpenAI Whisper | MIT | Downloaded from Hugging Face, only to transcribe on an NVIDIA GPU |

The licenses of the segmentation copy and of the community-1 PLDA are to be confirmed against their model cards before the first public release.

## Libraries

| Library | License |
|---|---|
| .NET runtime | MIT |
| [TinyASR](https://github.com/dkaraush/tinyasr) library (`tinyasr.dll`, built from a pinned commit and shipped on Windows) | Apache-2.0 (license text in `tinyasr/LICENSE-tinyasr.txt`) |
| [OpenVINO](https://github.com/openvinotoolkit/openvino) and [OpenVINO GenAI](https://github.com/openvinotoolkit/openvino.genai) runtime (shipped) | Apache-2.0 (license text in `openvino/LICENSE-openvino.txt`) |
| [oneTBB](https://github.com/uxlfoundation/oneTBB) (shipped with OpenVINO) | Apache-2.0 |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime), DirectML build (Windows) and the standard one (macOS) | MIT |
| [DirectML](https://github.com/microsoft/DirectML) (`DirectML.dll`, shipped) | Microsoft Software License Terms for DirectML (redistributable in applications built with machine learning frameworks) |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) | MIT |
| [whisper.cpp](https://github.com/ggml-org/whisper.cpp) and ggml, CUDA build (Whisper.net.Runtime.Cuda.Windows) | MIT. Downloaded from nuget.org on first use, only on an NVIDIA GPU |
| whisper.cpp and ggml, macOS build with Metal (Whisper.net.Runtime, shipped on macOS) | MIT |
| NVIDIA cuBLAS 13 (`cublas64_13.dll`, `cublasLt64_13.dll`) | [NVIDIA CUDA Toolkit EULA](https://docs.nvidia.com/cuda/eula/), redistributable files. Downloaded from NVIDIA's redistributable archive on first use, only on an NVIDIA GPU |
| [Microsoft.ML.Tokenizers](https://github.com/dotnet/machinelearning) | MIT |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia) and Inter font | MIT / OFL-1.1 |
| [Markdig](https://github.com/xoofx/markdig) | BSD-2-Clause |
| [Mavalonia](https://github.com/mlidbom/Mavalonia) | Apache-2.0 |
| [Mermaider](https://github.com/nullean/mermaider) (in Mavalonia, from [its author's fork](https://github.com/mlidbom/mermaider)), Copyright (c) 2025 Nullean, with parts of [beautiful-mermaid](https://github.com/lukilabs/beautiful-mermaid), Copyright (c) 2026 Craft Docs, [mermaid-ascii](https://github.com/AlexanderGrooff/mermaid-ascii), Copyright (c) 2023 Alexander Grooff, and [dagre](https://github.com/dagrejs/dagre), Copyright (c) 2012-2014 Chris Pettitt | MIT |
| [Svg.Skia](https://github.com/wieslawsoltes/Svg.Skia) (dependency of Mavalonia, for the diagrams), with [SVG.NET](https://github.com/svg-net/SVG) | MIT / MS-PL |
| [ExCSS](https://github.com/TylerBrinks/ExCSS) (dependency of Svg.Skia) | MIT |
| Microsoft.Extensions.ObjectPool (dependency of Mavalonia) | MIT |
| [AvaloniaEdit](https://github.com/AvaloniaUI/AvaloniaEdit) | MIT |
| [TextMateSharp](https://github.com/danipen/TextMateSharp) and its grammars | MIT |
| [Onigwrap](https://github.com/aikawayataro/Onigwrap) (shipped), with [Oniguruma](https://github.com/kkos/oniguruma) | MIT / BSD-2-Clause |
| [AngleSharp](https://github.com/AngleSharp/AngleSharp) | MIT |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT |
| [NAudio](https://github.com/naudio/NAudio) | MIT |
| [NLayer](https://github.com/naudio/NLayer) | MIT |
| [StreamJsonRpc](https://github.com/microsoft/vs-streamjsonrpc) | MIT |
| [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) (ModelContextProtocol) | Apache-2.0 |
| [MessagePack-CSharp](https://github.com/MessagePack-CSharp/MessagePack-CSharp) (dependency of StreamJsonRpc) | MIT |
| [Velopack](https://github.com/velopack/velopack) | MIT |
| [xUnit.net](https://github.com/xunit/xunit) (tests only) | Apache-2.0 |
