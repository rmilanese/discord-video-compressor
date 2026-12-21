using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace DiscordVideoCompressor;

/// <summary>Unpacks the embedded FFmpeg binaries and runs them as child processes.</summary>
static class Tools
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DiscordVideoCompressor");

    public static string FFmpeg => Path.Combine(Dir, "ffmpeg.exe");
    public static string FFprobe => Path.Combine(Dir, "ffprobe.exe");

    static readonly Lazy<Task> Ready = new(() => Task.Run(Extract));

    /// <summary>Completes once ffmpeg.exe and ffprobe.exe exist on disk.</summary>
    public static Task EnsureAsync() => Ready.Value;

    static void Extract()
    {
        Directory.CreateDirectory(Dir);
        var asm = Assembly.GetExecutingAssembly();
        foreach (var name in new[] { "ffmpeg.exe", "ffprobe.exe" })
        {
            using var res = asm.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"{name} is missing from the application.");
            var path = Path.Combine(Dir, name);
            var fi = new FileInfo(path);
            if (fi.Exists && fi.Length == res.Length) continue;

            var tmp = path + ".tmp";
            using (var fs = File.Create(tmp)) res.CopyTo(fs);
            File.Move(tmp, path, true);
        }
    }

    /// <summary>
    /// Runs a process with no window. stdout is handed to <paramref name="stdout"/>; stderr is collected.
    /// Cancelling kills the process and throws <see cref="OperationCanceledException"/>.
    /// </summary>
    public static async Task<(int ExitCode, string Stderr)> RunAsync(
        string exe, IEnumerable<string> args, Func<Stream, Task> stdout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("Could not start " + exe);
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });

        var errTask = p.StandardError.ReadToEndAsync();
        await stdout(p.StandardOutput.BaseStream);
        var err = await errTask;
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, err);
    }

    public static async Task<(int ExitCode, string Stdout, string Stderr)> RunTextAsync(
        string exe, IEnumerable<string> args, CancellationToken ct = default)
    {
        string text = "";
        var (code, err) = await RunAsync(exe, args, async s =>
        {
            using var r = new StreamReader(s, Encoding.UTF8);
            text = await r.ReadToEndAsync();
        }, ct);
        return (code, text, err);
    }

    public static string Inv(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    public static string FormatTime(double seconds)
    {
        var t = (long)Math.Floor(seconds + 0.0001);
        return t >= 3600
            ? $"{t / 3600}:{t / 60 % 60:00}:{t % 60:00}"
            : $"{t / 60}:{t % 60:00}";
    }

    /// <summary>Decimal megabytes, rounded down so a file under the limit never displays as the limit.</summary>
    public static string FormatMB(long bytes) =>
        (Math.Floor(bytes / 100_000.0) / 10).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
}

sealed record AudioTrack(int Index, string? Title, int Channels, string? Layout)
{
    public string ChannelText => Channels switch
    {
        1 => "mono",
        2 => "stereo",
        _ => string.IsNullOrEmpty(Layout) ? $"{Channels} ch" : Layout!,
    };

    public override string ToString() =>
        string.IsNullOrWhiteSpace(Title)
            ? $"Track {Index + 1} ({ChannelText})"
            : $"Track {Index + 1} — {Title!.Trim()} ({ChannelText})";
}

/// <summary>What ffprobe says about the source. Width/Height are as displayed (rotation applied).</summary>
sealed record MediaInfo(
    string Path, double Duration, int Width, int Height, double Fps,
    int VideoStreamIndex, long SizeBytes, IReadOnlyList<AudioTrack> Audio);

static class Probe
{
    public static async Task<MediaInfo> RunAsync(string path, CancellationToken ct = default)
    {
        await Tools.EnsureAsync();
        var (code, json, err) = await Tools.RunTextAsync(Tools.FFprobe, new[]
        {
            "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path,
        }, ct);
        if (code != 0) throw new InvalidDataException(FirstLine(err, "Not a readable video file."));

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        double duration = 0;
        if (root.TryGetProperty("format", out var fmt)) duration = Num(fmt, "duration");

        int vIndex = -1, w = 0, h = 0;
        double fps = 0;
        var audio = new List<AudioTrack>();

        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var type = Str(s, "codec_type");
                if (type == "video" && vIndex < 0)
                {
                    if (s.TryGetProperty("disposition", out var disp) && Num(disp, "attached_pic") == 1) continue;
                    vIndex = (int)Num(s, "index");
                    w = (int)Num(s, "width");
                    h = (int)Num(s, "height");
                    fps = Rate(Str(s, "avg_frame_rate"));
                    if (fps < 1 || fps > 240) fps = Rate(Str(s, "r_frame_rate"));
                    if (fps < 1 || fps > 240) fps = 30;
                    if (duration <= 0) duration = Num(s, "duration");

                    double rot = 0;
                    if (s.TryGetProperty("side_data_list", out var sdl) && sdl.ValueKind == JsonValueKind.Array)
                        foreach (var sd in sdl.EnumerateArray())
                            if (sd.TryGetProperty("rotation", out _)) rot = Num(sd, "rotation");
                    if (Math.Abs(Math.Abs(rot) % 180 - 90) < 1) (w, h) = (h, w);
                }
                else if (type == "audio")
                {
                    string? title = null;
                    if (s.TryGetProperty("tags", out var tags))
                        title = Str(tags, "title") ?? Str(tags, "name") ?? Str(tags, "handler_name");
                    if (title != null && title.EndsWith("Handler", StringComparison.OrdinalIgnoreCase)) title = null;
                    audio.Add(new AudioTrack(audio.Count, title, (int)Num(s, "channels"), Str(s, "channel_layout")));
                }
            }
        }

        if (vIndex < 0 || w <= 0 || h <= 0) throw new InvalidDataException("This file has no video.");
        if (duration <= 0) throw new InvalidDataException("Could not read the video's duration.");

        return new MediaInfo(path, duration, w, h, fps, vIndex, new FileInfo(path).Length, audio);
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static double Num(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
        if (v.ValueKind == JsonValueKind.String &&
            double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        return 0;
    }

    static double Rate(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        var parts = s.Split('/');
        if (!double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return 0;
        double d = 1;
        if (parts.Length > 1 && !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return 0;
        return d == 0 ? 0 : n / d;
    }

    public static string FirstLine(string text, string fallback)
    {
        foreach (var line in text.Split('\n'))
            if (!string.IsNullOrWhiteSpace(line)) return line.Trim();
        return fallback;
    }
}

static class Preview
{
    /// <summary>Grabs one still frame at <paramref name="time"/>, scaled to fit <paramref name="box"/>. Null if no frame.</summary>
    public static async Task<Image?> GrabAsync(MediaInfo info, double time, Size box, CancellationToken ct = default)
    {
        var img = await GrabOnce(info, Math.Clamp(time, 0, Math.Max(0, info.Duration - 0.05)), box, ct);
        // The last few frames of some files can't be seeked to; step back a little.
        if (img == null && time > 1) img = await GrabOnce(info, time - 1, box, ct);
        return img;
    }

    static async Task<Image?> GrabOnce(MediaInfo info, double time, Size box, CancellationToken ct)
    {
        double f = Math.Min((double)box.Width / info.Width, (double)box.Height / info.Height);
        int w = Math.Max(2, (int)(info.Width * f) / 2 * 2);
        int h = Math.Max(2, (int)(info.Height * f) / 2 * 2);

        using var ms = new MemoryStream();
        var (code, _) = await Tools.RunAsync(Tools.FFmpeg, new[]
        {
            "-hide_banner", "-loglevel", "error", "-nostdin",
            "-ss", Tools.Inv(time), "-i", info.Path,
            "-map", $"0:{info.VideoStreamIndex}", "-frames:v", "1",
            "-vf", $"scale={w}:{h}",
            "-f", "image2pipe", "-c:v", "bmp", "pipe:1",
        }, s => s.CopyToAsync(ms, ct), ct);

        if (code != 0 || ms.Length == 0) return null;
        try
        {
            ms.Position = 0;
            using var tmp = Image.FromStream(ms);
            return new Bitmap(tmp); // detach from the stream
        }
        catch
        {
            return null;
        }
    }
}
