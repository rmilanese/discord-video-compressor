namespace DiscordVideoCompressor;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        // Hidden developer hook: runs the pipeline with no window and writes a log.
        //   --selftest <log> [<input> <output> <targetMB> <fast|balanced|best> [<start> <end>] [cpu]]
        if (args.Length >= 2 && args[0] == "--selftest")
            return SelfTest(args).GetAwaiter().GetResult();

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(args.Length > 0 ? args[0] : null)); // a path lets "Open with" work
        return 0;
    }

    static async Task<int> SelfTest(string[] a)
    {
        using var log = new StreamWriter(a[1]) { AutoFlush = true };
        try
        {
            var gpu = await Gpu.DetectAsync();
            log.WriteLine(gpu.StatusText);
            if (a.Length < 6) return 0;

            var info = await Probe.RunAsync(a[2]);
            log.WriteLine($"{info.Width}x{info.Height} {info.Fps:0.##} fps {info.Duration:0.##} s");
            foreach (var t in info.Audio) log.WriteLine(t);

            bool cpuOnly = a[^1] == "cpu";
            double start = 0, end = info.Duration;
            if (a.Length >= 8 && double.TryParse(a[6], out var s) && double.TryParse(a[7], out var e)) (start, end) = (s, e);

            var job = new CompressJob(info, a[3], start, end, long.Parse(a[4]) * 1_000_000,
                Enum.Parse<SpeedMode>(a[5], true), cpuOnly ? null : gpu.Encoder,
                info.Audio.Select(t => t.Index).ToList());

            string last = "";
            var progress = new SyncProgress(p =>
            {
                var head = p.Status.Split('%')[0];
                head = head[..Math.Max(0, head.LastIndexOf(' ') + 1)];
                if (head != last) { last = head; log.WriteLine(p.Status); }
            });
            var result = await Compressor.RunAsync(job, progress, CancellationToken.None);
            log.WriteLine($"{result.Message} ({result.SizeBytes} bytes, success={result.Success})");
            return result.Success ? 0 : 1;
        }
        catch (Exception ex)
        {
            log.WriteLine("ERROR: " + ex);
            return 2;
        }
    }

    sealed class SyncProgress(Action<Prog> report) : IProgress<Prog>
    {
        public void Report(Prog value) => report(value);
    }
}
