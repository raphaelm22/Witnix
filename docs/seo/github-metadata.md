# GitHub repository metadata

Suggested description, website and topics for github.com/raphaelm22/Witnix. Not applied yet.

## Description (≤ 350 characters)

> Private, offline meeting recorder for Windows. Records Teams, Zoom or any call app, transcribes them locally with Whisper (NVIDIA CUDA, Intel GPU or CPU), identifies speakers with diarization, remembers voices, and lets Claude, Copilot and Cursor query your meetings through an MCP server. .NET fork of TalkTrack.

(313 characters.)

## Website

https://raphaelm22.github.io/Witnix/

## Topics (20)

GitHub topics are lowercase, use hyphens, and allow at most 20.

| Topic | Why |
|---|---|
| `meeting-recorder` | main search term |
| `transcription` | main search term |
| `speech-to-text` | common synonym |
| `whisper` | engine people search for |
| `whisper-cpp` | NVIDIA path |
| `openvino` | Intel GPU path |
| `speaker-diarization` | main feature |
| `pyannote` | diarization model people search for |
| `offline` | privacy angle |
| `privacy` | privacy angle |
| `local-ai` | privacy angle |
| `meeting-notes` | "AI meeting notes" searches |
| `microsoft-teams` | call app |
| `zoom` | call app |
| `meeting-transcription` | "meeting transcription" searches |
| `mcp-server` | AI integration |
| `model-context-protocol` | AI integration |
| `windows` | platform |
| `dotnet` | stack |
| `avalonia` | stack (UI) |

Left out to stay within 20: `cuda`, `google-meet` (untested), `audio-recorder`, `voice-recognition`, `ai-meeting-assistant`, `claude`, `csharp`.

## Command to apply

Run from any folder, with `gh` signed in as an account that can edit the repository:

```sh
gh repo edit raphaelm22/Witnix \
  --description "Private, offline meeting recorder for Windows. Records Teams, Zoom or any call app, transcribes them locally with Whisper (NVIDIA CUDA, Intel GPU or CPU), identifies speakers with diarization, remembers voices, and lets Claude, Copilot and Cursor query your meetings through an MCP server. .NET fork of TalkTrack." \
  --homepage "https://raphaelm22.github.io/Witnix/" \
  --add-topic meeting-recorder,transcription,speech-to-text,whisper,whisper-cpp,openvino,speaker-diarization,pyannote,offline,privacy,local-ai,meeting-notes,microsoft-teams,zoom,meeting-transcription,mcp-server,model-context-protocol,windows,dotnet,avalonia
```

Also worth setting by hand in the repository settings: a social preview image (1280×640), for example built from `docs/screenshots/main-dark.png`, so links shared on social networks and chat show the app.
