# FrameDeck 1.8.0

Extract `FrameDeck-v1.8-Windows-x64.zip` and run the included executable on 64-bit Windows. The executable is unsigned and includes FFmpeg for offline use.

- **Preview frames** opens an optional picker with per-frame checkboxes, playback timestamps, and navigation by frame number.
- Picked frames are exported in playback order to PowerPoint and a ZIP of full-resolution PNGs inside `Pictures/`. Selected exports also record each source frame number in the verification CSV.
- Time range, duration, file size, and slide count limits apply to selected exports.
- FrameDeck checks the source file when exporting a selection and asks you to reopen the picker if it detects a replacement.

The audit used a 4K test video with variable frame timing and independently generated reference images. It checked slide order, embedded PNG pixels, ZIP contents, and CSV dimensions and timestamps, including split decks and a trimmed export.
