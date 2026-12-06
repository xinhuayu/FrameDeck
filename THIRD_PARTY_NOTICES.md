# Third-party notices

FrameDeck runs FFmpeg as a separate program. The Windows release embeds the unmodified FFmpeg 9.1 Essentials binary from Gyan Doshi. The binary is distributed under GPLv3. [Windows build and licensing details](https://www.gyan.dev/ffmpeg/builds/#about-these-builds)

Use **FFmpeg source and license** in the app to save an archive containing the FFmpeg source, the GPLv3 license text, and Gyan’s build information. A copy of the FFmpeg license is in `third_party/FFmpeg-LICENSE.txt`. [FFmpeg source revision](https://github.com/FFmpeg/FFmpeg/commit/74e4393595cf2b5857f0da925c4e0dd74ea306e5)

The build expects these archives. It verifies each file before use.

| Archive | SHA-256 |
| --- | --- |
| [ffmpeg-9.1-essentials_build.zip](https://github.com/GyanD/codexffmpeg/releases/tag/9.1) | `b9bbbb3acece000cbeec994f856649354e52c773807841e78908374b24d658fd` |
| [ffmpeg-9.1.tar.xz](https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz) | `1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433` |
