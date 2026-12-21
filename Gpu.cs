using System.Management;

namespace DiscordVideoCompressor;

sealed record GpuResult(string? Encoder, string StatusText)
{
    public bool Available => Encoder != null;
}

static class Gpu
{
    static readonly (string Encoder, string Label, string Vendor, string[] NameHints)[] Candidates =
    {
        ("h264_nvenc", "NVENC", "NVIDIA", new[] { "nvidia" }),
        ("h264_qsv", "Quick Sync", "Intel", new[] { "intel" }),
        ("h264_amf", "AMF", "AMD", new[] { "amd", "radeon" }),
    };

    /// <summary>
    /// Test-encodes a 1-second blank clip with each hardware encoder and returns the first that works.
    /// FFmpeg's encoder list is not trusted: builds list all three even without the hardware.
    /// </summary>
    public static async Task<GpuResult> DetectAsync(CancellationToken ct = default)
    {
        await Tools.EnsureAsync();
        foreach (var c in Candidates)
        {
            if (!await TestEncode(c.Encoder, ct)) continue;

            var name = AdapterNames().FirstOrDefault(n =>
                c.NameHints.Any(h => n.Contains(h, StringComparison.OrdinalIgnoreCase)));
            var text = name != null
                ? $"GPU: {name} — {c.Label} available"
                : $"GPU: {c.Vendor} {c.Label} available";
            return new GpuResult(c.Encoder, text);
        }
        return new GpuResult(null, "GPU: none usable, CPU encoding only");
    }

    static async Task<bool> TestEncode(string encoder, CancellationToken ct)
    {
        try
        {
            var (code, _, _) = await Tools.RunTextAsync(Tools.FFmpeg, new[]
            {
                "-hide_banner", "-loglevel", "error", "-nostdin",
                "-f", "lavfi", "-i", "color=c=black:s=640x360:r=30:d=1",
                "-c:v", encoder, "-b:v", "500k", "-f", "null", "-",
            }, ct);
            return code == 0;
        }
        catch (OperationCanceledException) { throw; }
        catch { return false; }
    }

    /// <summary>GPU names from WMI Win32_VideoController.</summary>
    static List<string> AdapterNames()
    {
        var names = new List<string>();
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Name FROM Win32_VideoController");
            foreach (var o in searcher.Get())
                if (o["Name"] is string s && s.Length > 0) names.Add(s);
        }
        catch
        {
            // WMI unavailable: the status line falls back to the vendor name.
        }
        return names;
    }
}
