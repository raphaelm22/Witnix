# Contributing to Witnix

Thanks for helping. Bug reports, ideas, translations and pull requests are welcome, in English or Portuguese.

## Before you start

- **Bugs and ideas:** search the [issues](https://github.com/raphaelm22/Witnix/issues) first, then open one with the matching template.
- **Large changes:** open an issue before writing the code, so we can agree on the approach.
- **Security problems:** do not open an issue. Follow the [security policy](SECURITY.md).

**Never attach real recordings, transcripts, voice profiles or tokens** to an issue or pull request. They hold other people's voices and words. Check logs before pasting them.

## Build and test

You need the .NET SDK version in [global.json](global.json), on Windows or on a Mac with Apple silicon and the Xcode Command Line Tools (`xcode-select --install`). Each builds its own version; `dotnet build -p:WitnixPlatform=Windows` on a Mac checks that the Windows one still compiles.

```
dotnet build Witnix.slnx
dotnet test --solution Witnix.slnx
pwsh build/pack.ps1          # installer in artifacts/releases (Windows)
build/pack-mac.sh            # Witnix.app and a .dmg in artifacts/mac (macOS)
```

## Pull requests

1. Fork the repository and branch from `main`.
2. Keep one subject per pull request, and add or update tests for what you change.
3. Text shown to users goes in every file of `src/Witnix.App/Assets/i18n`.
4. The CI checks (`build-test` and `pack`) must pass before merging.

By contributing you agree that your work is released under the [MIT license](LICENSE), and to follow the [code of conduct](CODE_OF_CONDUCT.md).
