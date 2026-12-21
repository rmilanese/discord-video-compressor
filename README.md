# Discord Video Compressor

A small one-window Windows app that takes a video and saves a copy small enough to upload to Discord.

Drop a video in, optionally trim it, pick a size, click **Compress**. The saved file is guaranteed to be under the size you picked: the app measures the real file on disk and re-encodes lower if it overshoots.

## Features

- **Size cap you can trust:** 20 MB (Discord's free limit) or 10 MB, in decimal bytes. A file over the cap is never saved.
- **Trim** with a two-handle slider and still-frame preview. A shorter clip gets more quality.
- **Three modes:** Fast (GPU encoder if available), Balanced (2-pass x264 medium, default), Best (2-pass x264 slow).
- **GPU detection** for NVIDIA NVENC, Intel Quick Sync and AMD AMF, by actually test-encoding rather than trusting FFmpeg's encoder list.
- **Audio tracks:** all tracks are mixed into one by default (handy for game + mic recordings); untick any you don't want.
- Resolution and frame rate drop automatically to match the bitrate budget. Output is H.264/AAC MP4 with faststart, so it plays inline in Discord.
- One self-contained `.exe`: no .NET install needed, FFmpeg is bundled inside.

## Download

Grab `DiscordVideoCompressor.exe` from the [latest release](../../releases/latest) and run it. Windows 10/11, 64-bit.

It's large (~300 MB) because FFmpeg and the .NET runtime are packed inside. On first run FFmpeg is unpacked to `%LOCALAPPDATA%\DiscordVideoCompressor\`.

Windows SmartScreen may warn that the app is unrecognized since it isn't code-signed: click **More info → Run anyway**.

## Build from source

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
# 1. Fetch FFmpeg (gyan.dev essentials build) into .\ffmpeg\
powershell -ExecutionPolicy Bypass -File tools\get-ffmpeg.ps1

# 2. Run
dotnet run -c Release

# 3. Or publish the single .exe to .\publish\
dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
```

The design doc is in [docs/SPEC.md](docs/SPEC.md).

## License

GPL-3.0, see [LICENSE](LICENSE). The release `.exe` bundles FFmpeg from [gyan.dev](https://www.gyan.dev/ffmpeg/builds/), which is licensed under GPLv3; FFmpeg's source is available at [ffmpeg.org](https://ffmpeg.org/download.html).

Not affiliated with or endorsed by Discord.
