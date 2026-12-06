# FrameDeck 1.7.0

The Windows release is `FrameDeck-v1.7-Windows-x64.zip`. Extract it and run the included executable. The executable is unsigned.

- Exports one full-resolution PNG per PowerPoint slide in source playback order.
- Can limit the export to a time range and split the decks by duration, file size, or slide count.
- Checks the stored PNG dimensions against the decoded video frames and writes a CSV with the original timestamps, dimensions, and slide references.
- Can save the selected PNGs as a separate ZIP with a `Pictures/` folder and numbered names such as `xx_00001.png`.

The release was tested with 4K footage, variable frame rates, mixed frame dimensions, and split decks. The archived PNGs were checked against the images embedded in the PowerPoint decks.
