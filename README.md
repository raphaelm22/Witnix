# Witnix: private, offline meeting recorder and transcription for Windows

**Record Teams, Zoom or any call, transcribe it locally with Whisper, see who said what, and ask Claude, Copilot or Cursor about it via MCP. No cloud, no bot.**

[![License: MIT](https://img.shields.io/github/license/raphaelm22/Witnix)](LICENSE)
[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Platform: Windows](https://img.shields.io/badge/platform-Windows%2010%20%7C%2011-0078D4?logo=windows&logoColor=white)](#requirements)
[![CI](https://img.shields.io/github/actions/workflow/status/raphaelm22/Witnix/ci.yml?branch=main&label=CI)](https://github.com/raphaelm22/Witnix/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/raphaelm22/Witnix?include_prereleases&sort=semver)](https://github.com/raphaelm22/Witnix/releases)

> **Witnix is a fork of [TalkTrack](https://github.com/ObscureAintSecure/TalkTrack)** by ObscureAintSecure, a Python app, rewritten here in .NET under a new name. The design, file formats and algorithms come from that project, and full credit for them goes to its author. See [Credits](#credits).

![Witnix main window in the dark theme: the list of recorded meetings, a meeting transcript turn by turn beside its notes, and the audio player along the bottom](docs/screenshots/main-dark.png)

## What is Witnix?

Witnix is a free, open-source Windows app that records your calls and turns them into searchable transcripts on your own PC. It captures your microphone and the system audio, transcribes with Whisper on an NVIDIA or Intel GPU (or, without one, with a light engine on the CPU), tells the speakers apart, and remembers known voices across meetings, so names stay put. Nothing is sent to a transcription service: the audio and the text stay on your disk.

Then your AI assistant can read them. Witnix ships an [MCP server](#use-your-meetings-with-claude-copilot-and-cursor-mcp), so Claude, GitHub Copilot, Cursor and other AI tools can answer questions about your meetings, quote them and write minutes. It reads your recordings and changes nothing; its only action is turning on live transcription of the meeting being recorded, after asking you.

**Website:** [raphaelm22.github.io/Witnix](https://raphaelm22.github.io/Witnix/)

> **Status:** released. Get it from the [Microsoft Store](https://apps.microsoft.com/detail/9NP84SMBV7NN) or the [latest release](https://github.com/raphaelm22/Witnix/releases/latest). See the [architecture](docs/arquitetura/README.md) (in Portuguese).

## Contents

- [Screenshots](#screenshots)
- [Features](#features)
- [How it works](#how-it-works)
- [Privacy: your meetings stay on your PC](#privacy-your-meetings-stay-on-your-pc)
- [A prompt after each meeting](#a-prompt-after-each-meeting)
- [Use your meetings with Claude, Copilot and Cursor (MCP)](#use-your-meetings-with-claude-copilot-and-cursor-mcp)
- [Comparison with TalkTrack](#comparison-with-talktrack)
- [Measured performance](#measured-performance)
- [Using it next to TalkTrack](#using-it-next-to-talktrack)
- [Install](#install)
- [Requirements](#requirements)
- [FAQ](#faq)
- [Building from source](#building-from-source)
- [Contributing](#contributing)
- [Code signing policy](#code-signing-policy)
- [Credits](#credits)
- [License](#license)

## Screenshots

| | |
|---|---|
| ![Witnix in the light theme, showing a meeting transcript with speaker names and the notes panel](docs/screenshots/main-light.png) | ![Witnix recording a meeting live: microphone and system audio level meters, and the transcript appearing while the call goes on](docs/screenshots/recording-live-text.png) |
| Light theme (Hero) | Recording, with live transcription |
| ![Search across all recorded meetings by text or by meaning, search hits listed with their meeting and timestamp](docs/screenshots/search.png) | ![Witnix settings page with one-click MCP setup for AI coding assistants and chat apps](docs/screenshots/settings-mcp.png) |
| Search across meetings | MCP setup in the settings |
| ![Witnix with the sidebar listing the recordings by folder: a tree of folders and subfolders above, the recordings in no folder below](docs/screenshots/folders.png) | |
| Recordings organised in folders | |

## Features

**Recording**
- Records the microphone (one or two) and the system audio, or only chosen apps (Windows 11).
- Asks whether to stop when the meeting app releases the microphone.
- A meeting paused and resumed stays one recording: continue it from its header, or say so when Start is pressed soon after it stopped. Only the new part is transcribed, its speakers are matched by voice to the earlier ones (names kept), and the conversation and the waveform show where each part starts.
- Keeps running in the tray when the window is closed; updates from the GitHub releases.

**Transcription and speakers**
- Transcribes with Whisper large-v3-turbo on an NVIDIA GPU (CUDA, through whisper.cpp), an Intel GPU (OpenVINO), or the CPU; optionally while recording, so the text is ready seconds after Stop.
- On Windows without a supported GPU, a light engine ([TinyASR](https://github.com/dkaraush/tinyasr)) transcribes on the CPU several times faster, with more mistakes in English terms and, at times, a short passage missed. **Settings > Transcription** offers Automatic (the recommendation for your computer), Best quality (Whisper) and Light (TinyASR); a meeting made by the light engine can be transcribed again in the best quality.
- Tells who spoke (pyannote community-1, reimplemented in .NET) and recognises known voices across meetings (opt-in).
- The transcript turn by turn: who spoke and when, beside what they said as one paragraph; click the time or a sentence to listen from there, double-click a sentence to correct it. Initials avatars, and your own turns marked (told apart by the microphone track).

**Reviewing meetings**
- A player for the whole recording: the waveform to click anywhere in, 15 s back and forward, 1x to 2x without the voices going higher, and the line being heard highlighted and kept in sight (until you scroll elsewhere). Any line plays from there.
- Transcript editing, find and replace, undo; a filter for words or one person's turns; notes beside the conversation, formatted as you write them and with your screenshots and the pictures you paste in place, with a bar for titles, lists, tasks, links and the time in the meeting; copy the notes with a header: formatted, to paste into Teams, Outlook or Word, as plain text, or as Markdown; export to TXT.
- Your own tags on recordings, to list one kind of meeting from the sidebar (and from the MCP server).
- Times written in the notes (mm:ss) become links that play the meeting from there, and are marked on the audio and on the speech they point to.
- Search across recordings (Ctrl+K), by text or by meaning, in titles, speech, notes and tags, grouped by meeting.

**Organising**
- The list by day or by folder (Ctrl+1 / Ctrl+2). Folders go three levels deep and are only a label: no file moves on disk.
- Move recordings by drag and drop or "Move to…", with undo; select several to move, tag or delete them at once.
- A filter for the list (Ctrl+Shift+F): title or folder name, participants and tags.
- Delete sends the recording to the Recycle Bin.
- The sidebar folds away (Ctrl+B).

**AI assistants**
- An MCP server, so AI tools can answer questions about your meetings, quote them and write minutes. See [below](#use-your-meetings-with-claude-copilot-and-cursor-mcp).

**App**
- Settings in the VS Code style: categories, a search box, changes applied as you make them, voice profiles and system status in the same place, and a step by step for the Hugging Face token that checks it works.
- Portuguese (Brazil) and English, following Windows or chosen in the settings. A language is one JSON file in `src/Witnix.App/Assets/i18n`.
- Two themes, Dracula (dark, the default) and Hero (light), or following Windows, chosen in the settings.

## How it works

1. **Record.** Press Start. Witnix records your microphone and the system audio (what you hear from the call) as separate tracks. On Windows 11 it can capture only chosen apps instead.
2. **Transcribe.** After Stop, Whisper large-v3-turbo turns speech into text. While recording, you can turn on live transcription to read along: by default on Windows it is a draft from the light engine on the CPU, which Whisper redoes after Stop. Whisper runs on an NVIDIA GPU (whisper.cpp with CUDA), an Intel GPU (OpenVINO) or the CPU. Without a supported GPU, a new install on Windows uses the light engine, TinyASR, instead.
3. **Identify speakers.** Speaker diarization (pyannote community-1, reimplemented in .NET) splits the conversation by speaker. With voice profiles on, people you have named before are recognised in later meetings.
4. **Review and search.** Play, correct, tag, annotate and export the transcript, and search all meetings by text or by meaning.
5. **Ask your AI.** The MCP server lets AI tools read your meetings and add to their notes.

The app runs as three processes (UI, capture, inference), so a GPU driver hang cannot take the recording with it.

## Privacy: your meetings stay on your PC

- **Transcription and diarization run locally.** The audio is never uploaded to a transcription or AI service.
- **No bot joins the call.** Witnix records the audio your PC plays and captures, like any recorder on your machine.
- **What does use the network:** downloading the models on first use (from Hugging Face and the Witnix releases; for the light engine, TinyASR's models from [TelegramMessenger/TinyASR](https://huggingface.co/TelegramMessenger/TinyASR) on Hugging Face, about 32 MB for one language or 68 MB to detect it; on an NVIDIA GPU also the CUDA runtime from nuget.org and NVIDIA's redistributable archive), checking your Hugging Face token, and checking for updates on GitHub. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for where each model comes from.
- **No telemetry, no Witnix account.** The app sends no usage data anywhere.
- **Voice profiles are opt-in**, because voice embeddings are biometric data. You can manage and delete them in the settings.
- **The Hugging Face token lives in the Windows Credential Manager**, not in a settings file.
- **The prompt after a meeting sends text to your AI tool, only if you turn it on.** It is off by default. With it on (or when you click **Run prompt**), the meeting's transcript and notes go to the AI tool chosen in **Settings > AI**, which sends them to its own service under your account and its terms. The tool runs with no tools and no MCP servers, so what is said in a meeting cannot make it do anything. Audio is never sent.
- **The MCP server reads your recordings** (its only actions are adding to a meeting's notes when you ask, and turning on live transcription, after asking you) and runs locally, started by your AI tool. What the AI tool then does with the text it reads depends on that tool.

## A prompt after each meeting

**Settings > AI** keeps your prompts (minutes, actions and owners, briefing, or your own) and says when one runs once a meeting is transcribed: **never** (the default), **ask**, or **always** with the default prompt. The result is added at the end of the meeting's notes, under a heading with the prompt's name, the tool and the time. **Run prompt** on a meeting runs one again, or runs one on an older meeting. The meeting shows it running, for how long, and says when the result is in the notes or why it failed.

The tool supported is **Claude Code**, installed and signed in. It is run with no tools and no MCP servers. Codex CLI and Gemini CLI are not offered: their documentation gives no way to guarantee that.

## Use your meetings with Claude, Copilot and Cursor (MCP)

Witnix includes an [MCP (Model Context Protocol)](https://modelcontextprotocol.io/) server, so AI tools can answer questions about your meetings, quote them and write minutes.

- **One-click setup** from **Settings > Integrations (MCP)** for Claude Code and Claude Desktop, VS Code (GitHub Copilot), Cursor, Windsurf, Codex and Gemini CLI. Any other MCP client takes the copied configuration.
- **Reads, and adds notes when asked.** The AI can list, search and read your recordings, including by your tags and folders (subfolders included). Its one change is adding to a meeting's notes when you ask (`add_notes`): after your own notes, under a heading with its name and the time, never changing what is there. Transcripts and audio are never changed.
- **Live meetings.** While a meeting is being recorded, the AI can read it so far (`get_transcript('live')`) once live transcription is on; when it is off, the AI is told to ask you first and can turn it on for you (`start_live_transcription`).

Example questions: "What did we decide in yesterday's planning meeting?", "List the action items from my last call with the design team", "Write minutes for this meeting".

## Comparison with TalkTrack

- **No Python.** One installer with an auto-updater, instead of a clone and a virtual environment.
- **Faster after Stop.** Speaker diarization runs segmentation on the CPU and speaker embeddings on the GPU (Intel or NVIDIA) at the same time: 1.7–2x faster than TalkTrack on the same meetings in version 1.0.0, with the same result, and faster since.
- **A crash never costs the recording.** The UI, the capture and the inference run in three processes, so a GPU driver hang cannot take the recording with it.
- **The Hugging Face token lives in the Windows Credential Manager**, not in a settings file.

## Measured performance

On one laptop (Intel Core Ultra 7 265U, integrated Intel Graphics, 32 GB), real Teams meetings in Portuguese, same models in both apps, Witnix 1.0.0. One machine and a handful of meetings, so read these as an indication, not a benchmark. Later versions cluster speakers about 20x faster, with the same result; the diarization rows below have not been measured again on this machine (see the NVIDIA laptop's numbers further down).

| | TalkTrack | Witnix |
|---|---|---|
| Speaker diarization, 15 min meeting | 54 s | 32 s |
| Speaker diarization, 40 min | 163 s | 89 s |
| Speaker diarization, 50 min | 209 s | 106 s |
| Transcription, 15 min, Intel GPU | 129 s | 129 s (same engine, within noise) |
| Transcription, 15 min, CPU only | 700 s (faster-whisper int8) | 265 s (OpenVINO) |
| Installed size | 2.0 GB (virtual environment) | 248 MB (installer: 104 MB) |

- Most of the time after Stop is still Whisper, and there the two apps run the same OpenVINO engine: **transcription on the GPU is not faster**. The gain comes from diarization, and from transcribing while recording (live Whisper).
- The result is the same: transcripts differ by 0–0.1% of words, speaker labels agree on 99.1–99.7% of the audio frames, and known voices get the same scores.
- Live transcription is turned on per meeting, with the "Transcribe now" button in the recording view (or by an AI assistant through the MCP server, after asking you); turned on late, it catches up from the start, and it can be turned off again. Settings > Transcription says who writes it:
  - **Light draft** (recommended on Windows, and what a new install uses): TinyASR on the CPU, about 5% of one core. When the final text is Whisper's, the draft is thrown away after Stop and the whole recording is transcribed; when the final text is the light engine's, the draft is the text. A draft left without a final text is marked "Draft" until you ask for it.
  - **Live Whisper** (what an updated install keeps, and the only one on macOS): the text of a 15 min meeting is ready about 9 s after Stop, instead of 129 s. It costs some accuracy, 6.9% of words differ from a transcription of the whole file, and it keeps the GPU and the models busy for as long as the meeting lasts.
- The Worker runs below normal CPU priority and low memory priority, so the meeting app and the capture come first, and its pages are the first to be paged out when RAM is short.
- Peak memory while processing is 2.1–3.1 GB.
- On an NVIDIA GPU (another laptop: GeForce RTX 5070 Laptop, Core Ultra 7 255HX) the same 15 min take about 20 s instead of 129 s, and a 112 min meeting 76 s. It runs whisper.cpp instead of OpenVINO, so the text is not identical: on 15 min, 3.6% of words differ from the Intel GPU's, nearly all of them filler words ("tá", "né"), contractions ("pra"/"para") and the spelling of names (the same OpenVINO engine on two machines: 0.9%). Speaker diarization uses the NVIDIA GPU for its speaker embedder (ONNX Runtime with DirectML, the same result as OpenVINO): the 112 min meeting diarized in 41 s, against 148 s on that laptop's Intel iGPU and 437 s on its CPU.

## Using it next to TalkTrack

Witnix reads and writes the same recordings folder and the same voice profiles (`~/.talktrack/voice_profiles.json`) as TalkTrack, so you can switch back and forth. Its own settings live in `~/.witnix/`, imported once from TalkTrack's.

**Don't run both apps at the same time.** TalkTrack treats a recording folder without `metadata.json` as a crash leftover, and both apps update the voice profiles file.

## Install

Get Witnix from the [Microsoft Store](https://apps.microsoft.com/detail/9NP84SMBV7NN). The Store signs the app and keeps it updated, with no SmartScreen warning.

Or download `Witnix-win-Setup.exe` from the [latest release](https://github.com/raphaelm22/Witnix/releases/latest) and run it. It installs for your Windows user only (no administrator rights needed) and updates itself from then on. Beta versions and starting with Windows are only in this one.

The same installer is also on winget:

```powershell
winget install RaphaelNunes.Witnix
```

Until the installer is code signed and known to Windows, Microsoft Defender SmartScreen may say "Windows protected your PC". Choose **More info** and then **Run anyway**. See the [code signing policy](#code-signing-policy).

### macOS

The Mac version (Apple silicon, macOS 14.4 or newer) is built from source for now, see [Building from source](#building-from-source). It does not update itself. macOS asks for permissions as they are needed, all under System Settings > Privacy & Security:

- **Microphone** and **System Audio Recording**, on the first recording;
- **Accessibility** (optional), to name recordings after the Teams meeting;
- **Screen Recording** (optional), for screenshots into the notes.

A build that is not signed with a Developer ID is refused when it is first opened on another Mac: allow it in System Settings > Privacy & Security > Open Anyway.

## Requirements

- Windows 10 or 11 (per-app capture needs Windows 11), or a Mac with Apple silicon and macOS 14.4 or newer.
- A GPU is optional: without one everything runs on the CPU. There the light engine (TinyASR, shipped; its models are a ~32 MB or ~68 MB download) is the recommended one on Windows; Whisper also works, slower.
  - NVIDIA: a driver for CUDA 13 or newer and a Turing GPU (GeForce RTX 20 series) or newer. Nothing else to install: the CUDA build of whisper.cpp and NVIDIA's cuBLAS (~570 MB) and the model (~1.6 GB) are downloaded on the first transcription. Chosen automatically, or in Settings > Transcription.
  - Intel: the integrated or Arc GPU, through OpenVINO (shipped).
- For speaker diarization, a free Hugging Face token with the terms of [pyannote/speaker-diarization-community-1](https://huggingface.co/pyannote/speaker-diarization-community-1) accepted, as in TalkTrack. Settings > Speakers walks through it and checks the token.

## FAQ

**Does Witnix work offline?**
Transcription, speaker diarization, search and the MCP server all run on your PC. An internet connection is needed to download the models the first time (and, for full speaker diarization, to use your Hugging Face token) and to check for updates.

**Does it upload my audio or transcripts?**
No. Recordings and transcripts are files in your recordings folder, processed locally. The only downloads are models, runtimes and updates (see [Privacy](#privacy-your-meetings-stay-on-your-pc)). If you connect an AI tool through MCP, that tool reads the transcripts you let it read; if you turn on the [prompt after a meeting](#a-prompt-after-each-meeting), its transcript and notes go to your AI tool.

**Does it work with Microsoft Teams, Zoom and Google Meet?**
Witnix records the microphone and the system audio, so it does not depend on the meeting app and needs no bot in the call. It has been used with real Teams meetings (the measurements above); Zoom, Google Meet and other call apps go through the same system-audio capture and are expected to work, but have not been tested. Per-app capture (Windows 11) records only the apps you choose; for Teams and Zoom, recording the system audio is the reliable choice.

**Recording fails with `0x80070057` on every device. Why?**
Windows refused to open the audio stream for Witnix. When it happens with every microphone and output, the usual cause is security software that only lets trusted applications capture audio (host intrusion prevention, on a company computer for example; [Kaspersky documents this](https://support.kaspersky.com/KESWin/14.0/en-US/134861.htm)). Other apps, such as Teams, may keep working because they are already trusted. Ask for Witnix to be marked as trusted, or ask your IT team. The host log (`~/.witnix/logs`) records each device, format and error code.

**Do I need a GPU?**
No. NVIDIA (RTX 20 series or newer) and Intel integrated or Arc GPUs are supported, and run Whisper (a 15 min meeting: 129 s of transcription on an Intel GPU, about 20 s on an NVIDIA RTX 5070 Laptop). Without one, a new install on Windows uses the light engine, TinyASR, on the CPU: about 75 times faster than real time where it was measured, against 10 for Whisper large-v3-turbo, with more mistakes in English terms and a few more short passages missed. You can still choose Whisper there (6 to 18 minutes per hour of meeting). Updating from an earlier version keeps Whisper until you choose otherwise.

**Which languages does it transcribe?**
Whisper large-v3-turbo is a multilingual model, and the light engine speaks Portuguese, English, Spanish, French, German and Italian. In the settings you can have the language spoken in the meeting detected or pick one of those six. The measurements above are from meetings in Portuguese. The app itself is in English and Portuguese (Brazil).

**Is Witnix free?**
Yes. It is open source under the MIT license. Full speaker diarization needs a free Hugging Face account.

**Can I use it alongside TalkTrack?**
Yes, but not at the same time. See [Using it next to TalkTrack](#using-it-next-to-talktrack).

## Building from source

```
dotnet build Witnix.slnx
dotnet test --solution Witnix.slnx
pwsh build/pack.ps1          # installer in artifacts/releases (Windows)
build/pack-mac.sh            # Witnix.app and a .dmg in artifacts/mac (macOS)
```

`WITNIX_RECORDINGS=<folder>` makes the contract tests also read a real TalkTrack recordings folder (read only; nothing from it is copied).

## Contributing

Bug reports, ideas and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md). Report vulnerabilities privately, as in the [security policy](SECURITY.md).

## Code signing policy

Releases are **not code signed yet**, so Windows and security software see an unknown publisher. The release workflow is prepared to sign through [SignPath](https://about.signpath.io), and that stays off until there is a certificate.

- Committers and reviewers: [Raphael Nunes](https://github.com/raphaelm22)
- Approvers: [Raphael Nunes](https://github.com/raphaelm22)

Releases are built from this repository's source by its [release workflow](.github/workflows/release.yml) on GitHub Actions. Once signing is on, only Witnix's own binaries built there are signed, and every signing request is approved by hand; third-party libraries in the installer keep their own publishers' signatures.

Privacy: this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The only network requests it makes are downloading models, runtimes and updates and checking a Hugging Face token you enter; see [Privacy](#privacy-your-meetings-stay-on-your-pc).

## Credits

Witnix is a fork of [TalkTrack](https://github.com/ObscureAintSecure/TalkTrack), created by [ObscureAintSecure](https://github.com/ObscureAintSecure) and released under the MIT license. The idea, the recording and transcript file formats, and the algorithms (batch planning, time mapping, voice-profile matching, live transcription, meeting-end detection, diarization pipeline) were ported from its Python source. This is a derivative work, not an original one, and it keeps TalkTrack's copyright notice (see [LICENSE](LICENSE)).

Witnix has its own name and is not affiliated with or endorsed by the TalkTrack project. Models and libraries it uses are listed with their licenses in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## License

MIT. Copyright (c) 2026 Raphael Nunes. Portions derived from TalkTrack, Copyright (c) 2026 ObscureAintSecure. See [LICENSE](LICENSE).
