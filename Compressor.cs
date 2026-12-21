using System.Text;

namespace DiscordVideoCompressor;

enum SpeedMode { Fast, Balanced, Best }

readonly record struct Prog(string Status, int Percent);

sealed record CompressJob(
    MediaInfo Info, string OutputPath,
    double Start, double End,          // trim selection in seconds
    long TargetBytes, SpeedMode Mode,
    string? GpuEncoder,                // null = no usable hardware encoder
    IReadOnlyList<int> AudioTracks);   // audio-relative indexes of the checked tracks

sealed record CompressResult(bool Success, long SizeBytes, string Message);

/// <summary>The bitrate budget and the resolution / frame-rate table from the spec.</summary>
static class Budget
{
    public const double Aim = 0.95; // encoder aims for 95% of the ceiling

    public static readonly (int MinKbps, int MaxHeight, double MaxFps)[] Rows =
    {
        (2500, 1080, 60),
        (1000, 720, 30),
        (500, 480, 30),
        (250, 360, 30),
        (120, 240, 24),
        (0, 144, 15),
    };

    public static int LastRow => Rows.Length - 1;

    public static double TotalKbps(long targetBytes, double seconds) =>
        targetBytes * Aim * 8 / (seconds * 1000);

    /// <summary>Audio gets 8% of the total, kept between 16 and 128 kbps; stereo at 64 and up, mono below.</summary>
    public static (int Kbps, int Channels) Audio(double totalKbps)
    {
        int kbps = (int)Math.Round(Math.Clamp(totalKbps * 0.08, 16, 128));
        return (kbps, kbps >= 64 ? 2 : 1);
    }

    public static int RowFor(double videoKbps)
    {
        for (int i = 0; i < Rows.Length; i++)
            if (videoKbps >= Rows[i].MinKbps) return i;
        return LastRow;
    }

    /// <summary>The row the first encode attempt would use.</summary>
    public static int InitialRow(long targetBytes, double seconds, bool hasAudio)
    {
        double total = TotalKbps(targetBytes, seconds);
        return RowFor(total - (hasAudio ? Audio(total).Kbps : 0));
    }
}

sealed class EncodeFailedException(string message) : Exception(message);

static class Compressor
{
    public static async Task<CompressResult> RunAsync(CompressJob job, IProgress<Prog> progress, CancellationToken ct)
    {
        await Tools.EnsureAsync();

        var tempDir = Path.Combine(Path.GetTempPath(), "DiscordVideoCompressor", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            return await RunCore(job, tempDir, progress, ct);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    static async Task<CompressResult> RunCore(CompressJob job, string tempDir, IProgress<Prog> progress, CancellationToken ct)
    {
        double duration = job.End - job.Start;
        double aimBytes = job.TargetBytes * Budget.Aim;
        double total = Budget.TotalKbps(job.TargetBytes, duration);
        string targetText = $"{job.TargetBytes / 1_000_000} MB";

        bool audioOn = job.AudioTracks.Count > 0;
        string? gpu = job.Mode == SpeedMode.Fast ? job.GpuEncoder : null;

        int forcedRow = 0;      // lowest table row we are allowed to use
        int lastRow = -1;
        int triesAtRow = 0;
        bool pastLastRow = false;
        double fpsCap = 0;      // only used once past the last row
        int retry = 0;
        var tempOut = Path.Combine(tempDir, "out.mp4");

        while (true)
        {
            int audioKbps = 0, channels = 0;
            if (audioOn)
            {
                (audioKbps, channels) = Budget.Audio(total);
                // Audio at its floor would leave video nothing at all: audio drops out.
                if (total - audioKbps < 2) { audioOn = false; audioKbps = 0; }
            }
            double videoKbps = Math.Max(1, total - audioKbps);

            int row = Math.Max(Budget.RowFor(videoKbps), forcedRow);
            if (row != lastRow) { lastRow = row; triesAtRow = 0; }
            double maxFps = pastLastRow ? fpsCap : Budget.Rows[row].MaxFps;

            var settings = new EncodeSettings(
                (int)Math.Floor(videoKbps), Budget.Rows[row].MaxHeight, maxFps,
                audioOn ? audioKbps : 0, channels);

            string prefix = retry == 0 ? "" : $"Retry {retry} — ";
            try
            {
                await EncodeOnce(job, settings, gpu, tempDir, tempOut, prefix, progress, ct);
            }
            catch (EncodeFailedException) when (gpu != null)
            {
                // Hardware encoder refused these settings; redo this attempt on the CPU.
                gpu = null;
                continue;
            }

            // The ceiling is checked against the real file on disk.
            long size = new FileInfo(tempOut).Length;
            if (size <= job.TargetBytes)
            {
                File.Move(tempOut, job.OutputPath, true);
                bool droppedAudio = job.AudioTracks.Count > 0 && !audioOn;
                return new CompressResult(true, size,
                    $"Done — {Tools.FormatMB(size)}" + (droppedAudio ? " (audio removed to fit)" : ""));
            }

            // Over the ceiling: lower the bitrate and go again.
            total = total * (aimBytes / size) * 0.95;
            triesAtRow++;

            if (pastLastRow)
            {
                if (fpsCap > 1) fpsCap = Math.Max(1, fpsCap / 2);
                else if (audioOn) audioOn = false;
                else return new CompressResult(false, size, $"Can't fit this video in {targetText}. Try a shorter clip.");
            }
            else if (triesAtRow >= 2)
            {
                if (row < Budget.LastRow) forcedRow = row + 1;
                else { pastLastRow = true; fpsCap = Budget.Rows[row].MaxFps / 2; }
            }
            retry++;
            progress.Report(new Prog($"Retry {retry} — lowering bitrate", 0));
        }
    }

    sealed record EncodeSettings(int VideoKbps, int MaxHeight, double MaxFps, int AudioKbps, int Channels);

    static async Task EncodeOnce(
        CompressJob job, EncodeSettings s, string? gpu, string tempDir, string tempOut,
        string prefix, IProgress<Prog> progress, CancellationToken ct)
    {
        var info = job.Info;
        double duration = job.End - job.Start;
        bool trimmed = job.Start > 0.01 || job.End < info.Duration - 0.01;
        int passes = job.Mode == SpeedMode.Fast ? 1 : 2;
        var passLog = Path.Combine(tempDir, "x264");

        // Video filters: frame rate, then scale (never up; the short side is the "p" number).
        var vf = new StringBuilder($"[0:{info.VideoStreamIndex}]");
        if (info.Fps > s.MaxFps + 0.01) vf.Append($"fps={Tools.Inv(s.MaxFps)},");
        double f = Math.Min(1.0, (double)s.MaxHeight / Math.Min(info.Width, info.Height));
        int w = Math.Max(2, (int)Math.Round(info.Width * f) / 2 * 2);
        int h = Math.Max(2, (int)Math.Round(info.Height * f) / 2 * 2);
        vf.Append($"scale={w}:{h},format=yuv420p[v]");

        for (int pass = 1; pass <= passes; pass++)
        {
            bool analysisOnly = passes == 2 && pass == 1;
            bool withAudio = s.AudioKbps > 0 && !analysisOnly;

            var args = new List<string>
            {
                "-hide_banner", "-y", "-nostdin", "-loglevel", "error", "-nostats", "-progress", "pipe:1",
            };
            if (trimmed) args.AddRange(new[] { "-ss", Tools.Inv(job.Start), "-t", Tools.Inv(duration) });
            args.AddRange(new[] { "-i", info.Path });

            var graph = vf.ToString();
            string? audioMap = null;
            if (withAudio)
            {
                if (job.AudioTracks.Count == 1)
                {
                    audioMap = $"0:a:{job.AudioTracks[0]}";
                }
                else
                {
                    // normalize=0 keeps each track at its original volume.
                    var inputs = string.Concat(job.AudioTracks.Select(i => $"[0:a:{i}]"));
                    graph += $";{inputs}amix=inputs={job.AudioTracks.Count}:normalize=0[a]";
                    audioMap = "[a]";
                }
            }
            args.AddRange(new[] { "-filter_complex", graph, "-map", "[v]" });

            string bv = $"{s.VideoKbps}k";
            if (gpu != null)
            {
                args.AddRange(new[] { "-c:v", gpu, "-b:v", bv, "-maxrate", bv, "-bufsize", $"{s.VideoKbps * 2}k" });
            }
            else if (passes == 1)
            {
                args.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast",
                    "-b:v", bv, "-maxrate", bv, "-bufsize", $"{s.VideoKbps * 2}k" });
            }
            else
            {
                args.AddRange(new[] { "-c:v", "libx264", "-preset", job.Mode == SpeedMode.Best ? "slow" : "medium",
                    "-b:v", bv, "-pass", pass.ToString(), "-passlogfile", passLog });
            }

            if (analysisOnly)
            {
                args.AddRange(new[] { "-an", "-f", "null", "NUL" });
            }
            else
            {
                if (withAudio)
                {
                    args.AddRange(new[] { "-map", audioMap!, "-c:a", "aac",
                        "-b:a", $"{s.AudioKbps}k", "-ac", s.Channels.ToString() });
                    if (s.AudioKbps < 40) args.AddRange(new[] { "-ar", "24000" });
                }
                else
                {
                    args.Add("-an");
                }
                args.AddRange(new[] { "-map_chapters", "-1", "-movflags", "+faststart", "-f", "mp4", tempOut });
            }

            int thisPass = pass;
            int lastPct = -1;
            void Report(int pct)
            {
                if (pct == lastPct) return;
                lastPct = pct;
                string text = passes == 2 ? $"Pass {thisPass} of 2 — {pct}%" : $"Encoding — {pct}%";
                if (prefix.Length > 0) text = prefix + char.ToLowerInvariant(text[0]) + text[1..];
                progress.Report(new Prog(text, ((thisPass - 1) * 100 + pct) / passes));
            }

            Report(0);
            var (code, err) = await Tools.RunAsync(Tools.FFmpeg, args, async stdout =>
            {
                using var reader = new StreamReader(stdout);
                while (await reader.ReadLineAsync() is { } line)
                {
                    // out_time_us (and the misnamed out_time_ms) are both microseconds.
                    if (!line.StartsWith("out_time_us=", StringComparison.Ordinal)) continue;
                    if (!long.TryParse(line.AsSpan(12), out var us) || us < 0) continue;
                    Report((int)Math.Clamp(us / 1e6 / duration * 100, 0, 100));
                }
            }, ct);

            if (code != 0)
                throw new EncodeFailedException(Probe.FirstLine(err, $"FFmpeg failed (exit code {code})."));
            Report(100);
        }
    }
}
