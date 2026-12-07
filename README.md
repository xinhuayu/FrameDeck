# FrameDeck

FrameDeck converts a video into PowerPoint on 64-bit Windows 10 and 11. It embeds one lossless PNG per slide at the frame’s original pixel dimensions, in playback order.

**[Download FrameDeck v1.9.1 for Windows (64-bit ZIP)](https://github.com/xinhuayu/FrameDeck/releases/download/v1.9.1/FrameDeck-v1.9.1-Windows-x64.zip)**

## Run the release

Download and extract the Windows ZIP, then double-click the executable. PowerPoint is optional for creating the decks. [FrameDeck v1.9.1 release](https://github.com/xinhuayu/FrameDeck/releases/tag/v1.9.1)

![FrameDeck main window showing the all-frames default and the optional picker button on the right](docs/framedeck.png)

The released app runs offline. When you open the frame picker or start an export, FrameDeck extracts its bundled `ffmpeg.exe` to a temporary folder and runs it to decode the video. It cleans up the temporary files afterward. Select **FFmpeg source and license** in the app to save the bundled source archive, license, and build notes.

[Download the FFmpeg 9.1 source and license ZIP](https://github.com/xinhuayu/FrameDeck/releases/download/v1.9.1/FFmpeg-9.1-source-and-license.zip)

Choose a video, then select **Create PowerPoint** to export all frames by default. You can set a start and end time, or split the export by duration, file size, or slide count. The start time is included and the end time is excluded. Leave the end blank to export through the last frame.

FrameDeck checks every embedded PNG’s dimensions and saves a verification CSV. Its timestamps are in seconds from the beginning of the full video. Enable **Save frame ZIP** to package the same PNGs in the ZIP’s `Pictures/` folder. The default filenames are `xx_00001.png`, `xx_00002.png`, and so on.

## Pick individual frames

![FrameDeck timeline and thumbnails, with frame 9 in the large preview and check marks on the selected thumbnails](docs/frame-picker.png)

Choose a video, then select **Preview and select frames (optional)** on the right below the video file row. Drag the timeline to scrub through the video. Use **Previous** and **Next** to step one frame at a time, enter a frame number to jump directly, or click one of the 11 nearby thumbnails to see it in the large preview.

Select **Inspect full resolution** to check a frame at **Actual size (100%)**. Tick **Include this frame** in either view to mark the frame for export. Select **Use selected frames**, then **Create PowerPoint**. FrameDeck exports the checked frames in playback order to PowerPoint and a ZIP of full-resolution PNGs. Any active time range and split limits also apply.

The verification CSV lists each exported frame’s source frame number and its original timestamp in seconds. The export frame number also identifies the corresponding PNG in the ZIP.

## Build from source

Run this from the repository root on 64-bit Windows with .NET Framework 4.8 or later.

```powershell
.\build.ps1
```

The build downloads these pinned archives when they are missing from `.build/downloads/`. It verifies both archives against their SHA-256 hashes before use.

| Archive | What it provides |
| --- | --- |
| [`ffmpeg-9.1-essentials_build.zip`](https://github.com/GyanD/codexffmpeg/releases/download/9.1/ffmpeg-9.1-essentials_build.zip) | Gyan’s prebuilt Windows `ffmpeg.exe`, license, and build notes |
| [`ffmpeg-9.1.tar.xz`](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz) | The upstream FFmpeg source for the bundled source-and-license archive |

The Windows C# compiler (`csc.exe`) compiles only FrameDeck’s C# files in `src/`. The build embeds the prebuilt `ffmpeg.exe` and the source-and-license archive in the app. The finished executable and Windows ZIP go into `dist/`.

To build with files you already downloaded, pass `-CacheDirectory` and supply the two archives listed in [Third-party notices](THIRD_PARTY_NOTICES.md).

## Source and release

- `src/` contains the Windows app, video processing, PowerPoint writer, and resolution verifier.
- `assets/` contains the app icon, manifest, and PowerPoint theme.
- `build.ps1` embeds FFmpeg and packages the Windows release.
- [Release notes](RELEASE_NOTES.md) describe the `v1.9.1` release.
