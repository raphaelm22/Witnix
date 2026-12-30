# Screenshots

The PNGs here are drawn by the real Witnix windows. They run headless with Skia and load a made-up library: the people, companies and meetings are all fictional. Each screen comes at 1x and at 2x (`@2x`) for high-DPI pages.

## Regenerate

From the repository root, in PowerShell:

```powershell
$env:WITNIX_DOCS_SCREENSHOTS = "$PWD\docs\screenshots"; dotnet test --project tests/Witnix.App.Tests --filter-class Witnix.App.Tests.ScreenshotGenerator
```

Bash:

```bash
WITNIX_DOCS_SCREENSHOTS="$PWD/docs/screenshots" dotnet test --project tests/Witnix.App.Tests --filter-class Witnix.App.Tests.ScreenshotGenerator
```

The generator is the test `ScreenshotGenerator` (`tests/Witnix.App.Tests/ScreenshotGenerator.cs`). When `WITNIX_DOCS_SCREENSHOTS` is not set, the test is skipped, so CI and a plain `dotnet test` are unaffected. Each run overwrites the files with the same names. The fake library is in `ScreenshotData.cs`: edit it there to change titles, people, the transcript or the notes.

Today's meetings are placed a few hours before the time you run the generator, so the list always shows "Today", "Yesterday" and so on. The dates and times in the images therefore change from one run to the next.

## Files

| File | Shows |
| --- | --- |
| `main-dark.png` | Main window, Dracula theme: the recordings list grouped by day, a transcribed meeting with its speakers, the transcript beside the notes, and the audio player |
| `main-light.png` | The same in the Hero light theme |
| `main-dark-pt-BR.png` | Main window in Portuguese (Brazil) with a Portuguese library |
| `folders.png` | The sidebar by folder: the tree and the recordings in no folder |
| `search.png` | Search across recordings: the hits for "pricing", each with its meeting and timestamp |
| `recording-live.png` | A recording in progress: timer, waveform, mic and system levels, "Transcribe now" |
| `recording-live-text.png` | A recording in progress with live transcription on, text arriving |
| `meeting-end.png` | The "Did the meeting end?" prompt with its countdown |
| `settings-mcp.png` | Settings > Integrations (MCP): one-click install for the AI tools found on the computer |
| `settings-mcp-pt-BR.png` | The same in Portuguese (Brazil) |
| `settings-transcription.png` | Settings > Transcription |
| `settings-appearance.png` | Settings > Appearance |
