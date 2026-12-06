# FrameDeck

FrameDeck converts a video into PowerPoint on 64-bit Windows 10 and 11. It embeds one lossless PNG per slide at the frame’s original pixel dimensions, in playback order.

## Run the release

From the project ZIP, open `release/FrameDeck-v1.7-Windows-x64.zip`. Extract it and double-click the executable. FFmpeg is built into the executable. Exports run offline and PowerPoint is optional for creating the decks.

Choose a video, then select **Create PowerPoint**. You can set a start and end time, or split the export by duration, file size, or slide count. The start time is included and the end time is excluded. Leave the end blank to export through the last frame.

FrameDeck checks every embedded PNG’s dimensions and saves a verification CSV. Its timestamps are in seconds from the beginning of the full video. Enable **Save frame ZIP** to package the same PNGs in the ZIP’s `Pictures/` folder. The default filenames are `xx_00001.png`, `xx_00002.png`, and so on.

## Build from source

Run this from the repository root on 64-bit Windows with .NET Framework 4.8 or later.

```powershell
.\build.ps1
```

The build uses the Windows C# compiler and checks both pinned FFmpeg archives against their SHA-256 hashes. Downloads are cached in `.build/downloads/`. The built executable and release ZIP go into `dist/`.

To build with files you already downloaded, pass `-CacheDirectory` and supply the two archives listed in [Third-party notices](THIRD_PARTY_NOTICES.md).

## Source and release

- `src/` contains the Windows app, video processing, PowerPoint writer, and resolution verifier.
- `assets/` contains the app icon, manifest, and PowerPoint theme.
- `build.ps1` embeds FFmpeg and packages the Windows release.
- [Release notes](RELEASE_NOTES.md) describe the `v1.7.0` release.

The project archive contains a local Git repository on `main`, tagged `v1.7.0`. The `release/` folder contains the tested Windows ZIP and its checksum. If you publish the repository on GitHub, attach the Windows ZIP to a release for that tag.
