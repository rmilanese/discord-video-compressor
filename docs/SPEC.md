# Discord Video Compressor — Spec

Nov 10, 2026

## Purpose and scope

A one-window Windows app that takes one video and saves a copy small enough to upload to Discord. It does that one job and nothing else.

- **In v1:** drag and drop or browse for one file, trim with a slider, GPU status, three speed/quality modes, audio track selection, a guaranteed size cap.
- **Not in v1:** cropping, batch queues, subtitles, other output formats, Mac or Linux.

## Size target

Default target is **20 MB** (Discord's free limit since August 13, 2026), with **10 MB** kept in the dropdown in case Discord lowers it again. The saved file is never larger than the selected target in decimal bytes: 20,000,000 or 10,000,000. The encoder aims for 95% of that so normal overshoot still lands under the line.

- Use decimal bytes, not MiB (20 MiB is 20,971,520). Decimal is the smaller reading of "MB", so it is safe either way.
- The ceiling is checked against the real file on disk after encoding, not an estimate (see Size guarantee).
- Source for the 20 MB change: [Dexerto](https://www.dexerto.com/entertainment/discord-raises-free-upload-limit-to-20mb-after-lowering-it-two-years-ago-3398251/).

## Window layout and visual style

Fixed-size portrait window, about 420 × 640 px, not resizable. The top half is the drop zone; the bottom half holds GPU status, options and the Compress button.

&#91;embedded content\]

- Native Windows controls and the system font (Segoe UI 9 pt). No custom theme.
- Square corners, 1 px borders, flat fills. No rounded cards, pill buttons, shadows, gradients or animations.
- Sections separated by classic group boxes, not floating cards.
- Drop zone: a plain rectangle with a 1 px dashed border. The border turns solid and highlighted while a file is dragged over it.
- After a file loads, the drop zone becomes the preview frame and trim bar (see Trim), with one line of file info under it: name, duration, resolution, size. Dropping or browsing again replaces the file.
- Compress is greyed out until a file loads. One status line under the progress bar: "Pass 1 of 2 — 43%", "Retry 1 — lowering bitrate", "Done — 18.7 MB".

## Trim

Two handles on a slider set the start and end; no typed start/stop fields. The trimmed length is what the size budget uses, so a shorter clip gets more quality.

- The slider sits directly under the preview frame. Dragging either handle shows the frame at that point.
- Preview is a still frame, not playback. The app grabs one frame with FFmpeg at the handle's position (`-ss <time> -frames:v 1`). This keeps it simple; live playback would need a video player library.
- A read-only label beside the slider shows the selection, for example "0:12 – 0:47 (35 s)". It cannot be typed into.
- Handles start at the very beginning and end, so ignoring the slider compresses the whole video.
- WinForms has no two-handle slider built in, so this is a small custom control. It is the one piece of v1 that takes real UI work. If it drags on, ship without trim and add it after.

## GPU detection

At startup the app test-encodes a 1-second blank clip with each hardware encoder, and uses the first one that works. Checking FFmpeg's encoder list is not enough: common Windows builds list all three encoders even on PCs without that hardware.

| Order | Hardware | FFmpeg encoder |
| --- | --- | --- |
| 1 | NVIDIA (NVENC) | `h264_nvenc` |
| 2 | Intel (Quick Sync) | `h264_qsv` |
| 3 | AMD (AMF) | `h264_amf` |

- The check runs in the background so the window opens instantly. Status line reads "Checking GPU..." until it finishes.
- Status line results: "GPU: NVIDIA NVENC available", or "GPU: none usable, CPU encoding only". The GPU name comes from Windows (WMI `Win32_VideoController`).
- A small square next to the text: green when hardware encoding works, grey when it doesn't.
- Hardware decoding is not needed for v1; only encoding uses the GPU.

## Speed vs quality modes

Three radio buttons, Balanced selected by default. All three output H.264, because it plays inline in Discord everywhere.

| Mode | Encoder | Passes | Speed | Quality at the same size |
| --- | --- | --- | --- | --- |
| Fast | GPU encoder if found, else CPU x264 `veryfast` | 1 | Fastest | Lowest |
| Balanced | CPU x264 `medium` | 2 | Medium | Good |
| Best | CPU x264 `slow` | 2 | Slowest | Best |

- The GPU only drives Fast mode. At very low bitrates, two-pass CPU x264 usually looks clearly better than GPU encoders; the GPU's advantage is speed.
- Two-pass is also more accurate at hitting a size, so Balanced and Best will rarely need a retry. Fast will retry more often.
- If no GPU is found, the Fast label still works and just uses the CPU.

## Audio tracks

By default every audio track in the file is mixed into one stereo track. This covers the common case of game recordings with game audio and mic on separate tracks.

- The Audio tracks box lists each track with a checkbox, all checked: "Track 1 — Game audio (stereo)". The name comes from the track's title tag if it has one.
- Two or more checked: mixed into one track. One checked: that track alone, no mixing. None checked: no audio, and its bits go to the video.
- Mixing uses FFmpeg's `amix` filter with `normalize=0`, so each track keeps its original volume (by default `amix` turns each input down).
- Output audio is AAC. Audio gets 8% of the total bitrate budget, kept between 16 and 128 kbps: stereo at 64 kbps and up, mono below. Audio can never eat more than a small slice of the budget (see Size guarantee for examples).
- A file with no audio shows "No audio tracks" and the box is greyed out.

## Size guarantee

The app calculates a bitrate, encodes, measures the real file on disk, and re-encodes lower if it is over. A file over the ceiling is never saved.

&#91;embedded content\]

**Bitrate budget**

```latex
\text{video kbps} = \frac{\text{target bytes} \times 0.95 \times 8}{\text{duration in seconds} \times 1000} - \text{audio kbps}
```

Audio takes 8% of the total, between 16 and 128 kbps (see Audio tracks); video gets the rest.

| Clip | Target | Total budget | Audio | Video |
| --- | --- | --- | --- | --- |
| 60 s | 20 MB | 2,533 kbps | 128 kbps stereo | 2,405 kbps (720p) |
| 60 s | 10 MB | 1,267 kbps | 101 kbps stereo | 1,165 kbps (720p) |
| 10 min | 20 MB | 253 kbps | 20 kbps mono | 233 kbps (240p) |

**Resolution and frame rate from the budget.** Starting values to tune by testing real clips. Never upscale; a 480p source stays 480p.

| Video bitrate | Max height | Max fps |
| --- | --- | --- |
| 2,500 kbps and up | 1080p | 60 |
| 1,000–2,500 kbps | 720p | 30 |
| 500–1,000 kbps | 480p | 30 |
| 250–500 kbps | 360p | 30 |
| 120–250 kbps | 240p | 24 |
| Under 120 kbps | 144p | 15 |

**Retry and fallback**

1. After each encode, read the file size from disk.
2. Over the ceiling: new bitrate = old bitrate × (aim ÷ actual size) × 0.95, then encode again. Audio is recalculated from the new total each time, so the 8% split holds.
3. After two failed tries at one setting, drop one row in the table.
4. Past the last row: halve the frame rate on every retry that is still over (15, 7.5, 3.75 fps and so on, down to 1 fps). At the 16 kbps audio floor, audio drops out.
5. Still over at 1 fps with no audio: save nothing and show "Can't fit this video in 20 MB. Try a shorter clip." This only happens with videos several hours long.

Before encoding, if the budget lands in the bottom two rows, the status line warns: "Long video — expect very low quality."

## Output file

An MP4 (H.264 video, AAC audio), saved wherever you choose in a standard Save As dialog.

- Clicking Compress opens the Save As dialog first, pre-filled with `<name>_discord.mp4` in the original's folder. Encoding starts after you pick a location, so you are not prompted after waiting.
- Windows' own dialog handles the "file already exists, replace?" prompt. The app refuses to save over the original video.
- Write with `-movflags +faststart` so Discord can start playing before the whole file loads.
- Encode to a temp file and only move it to the chosen path after the size check passes. A file over the ceiling never appears there.
- When done, the status line shows the exact size ("Done — 18.7 MB") and an **Open folder** button appears.
- A **Cancel** button replaces Compress while encoding. Cancel stops FFmpeg and deletes temp files.

## Tech stack

**C# with WinForms** on the current .NET LTS, delivered as **one .exe** with FFmpeg packed inside.

- WinForms draws real Windows controls: square buttons, classic group boxes, system font. That gets you the non-bubble look with no styling work.
- Drag and drop, file dialogs, progress bars and background tasks are all built in.
- **Single .exe:** publish as self-contained single-file (`dotnet publish -r win-x64 --self-contained -p:PublishSingleFile=true`), so the PC doesn't need .NET installed.
- `ffmpeg.exe` and `ffprobe.exe` are embedded as resources and unpacked to `%LOCALAPPDATA%\DiscordVideoCompressor\` on first run. The user only ever sees the one .exe. Expect it to be large, mostly from FFmpeg.
- The app runs FFmpeg as a child process and reads progress from `-progress pipe:1`. `ffprobe` supplies duration, resolution and the audio track list.
- FFmpeg: a standard Windows build from gyan.dev or BtbN, which include x264 and the three GPU encoders. That build is GPLv3, so the app is released under GPL-3.0 too.
- **Icon:** a large generic video thumbnail on the left, a lightning bolt down the middle, a small copy of the thumbnail on the right. Saved as a multi-size `.ico` (16, 32, 48, 256 px) and set with `<ApplicationIcon>` in the `.csproj`.

## Decisions

All open questions from the first draft are settled (Nov 10).

| Question | Decision |
| --- | --- |
| Target size | 20 MB default, 10 MB kept in the dropdown |
| Videos too long to fit | Keep lowering: halve fps on each retry, audio held to its 8% share |
| Trim | In v1 if the slider is easy: two handles, still-frame preview, no text fields. Otherwise skip |
| Copy to clipboard | Not needed. Save As dialog instead |
| HEVC / AV1 | Skipped. H.264 only for the MVP |
| Window | Fixed size |
| Language | C#, single .exe, custom icon |
