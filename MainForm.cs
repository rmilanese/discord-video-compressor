using System.Diagnostics;

namespace DiscordVideoCompressor;

sealed class MainForm : Form
{
    const string VideoFilter =
        "Video files|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.flv;*.m4v;*.ts;*.mpg;*.mpeg|All files|*.*";

    readonly DropZone _zone = new();
    readonly RangeSlider _slider = new();
    readonly Label _selLabel = new();
    readonly Label _infoLabel = new();
    readonly Button _browse = new();

    readonly GroupBox _gpuBox = new();
    readonly Panel _gpuSquare = new();
    readonly Label _gpuLabel = new();

    readonly GroupBox _optBox = new();
    readonly ComboBox _target = new();
    readonly RadioButton _fast = new(), _balanced = new(), _best = new();

    readonly GroupBox _audioBox = new();
    readonly CheckedListBox _audioList = new();
    readonly Label _noAudio = new();

    readonly ProgressBar _progress = new();
    readonly Label _status = new();
    readonly Button _compress = new();
    readonly Button _openFolder = new();

    MediaInfo? _info;
    string? _gpuEncoder;
    CancellationTokenSource? _cts;
    string? _lastOutput;

    double? _pendingPreview;
    bool _previewBusy;

    readonly string? _initialFile;

    public MainForm(string? initialFile = null)
    {
        Text = "Discord Video Compressor";
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(420, 610);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); } catch { }

        _initialFile = initialFile;
        BuildLayout();
        WireEvents();
        UpdateIdleStatus();
    }

    // ---------------------------------------------------------------- layout

    void BuildLayout()
    {
        SuspendLayout();

        _zone.SetBounds(10, 10, 400, 226);
        _zone.AllowDrop = true;
        _zone.Cursor = Cursors.Hand;

        _slider.SetBounds(10, 242, 262, 22);
        _slider.Enabled = false;

        _selLabel.SetBounds(276, 242, 134, 22);
        _selLabel.TextAlign = ContentAlignment.MiddleRight;

        _infoLabel.SetBounds(10, 271, 320, 17);
        _infoLabel.AutoEllipsis = true;
        _infoLabel.Text = "No file loaded";

        _browse.SetBounds(335, 267, 75, 23);
        _browse.Text = "Browse...";

        _gpuBox.SetBounds(10, 296, 400, 44);
        _gpuBox.Text = "GPU";
        _gpuSquare.SetBounds(12, 21, 11, 11);
        _gpuSquare.BorderStyle = BorderStyle.FixedSingle;
        _gpuSquare.BackColor = Color.Gray;
        _gpuLabel.SetBounds(30, 18, 362, 17);
        _gpuLabel.AutoEllipsis = true;
        _gpuLabel.Text = "Checking GPU...";
        _gpuBox.Controls.AddRange(new Control[] { _gpuSquare, _gpuLabel });

        _optBox.SetBounds(10, 344, 400, 74);
        _optBox.Text = "Options";
        var targetLabel = new Label { Text = "Target size:", AutoSize = true, Location = new Point(12, 23) };
        _target.SetBounds(90, 19, 80, 23);
        _target.DropDownStyle = ComboBoxStyle.DropDownList;
        _target.Items.AddRange(new object[] { "20 MB", "10 MB", "50 MB" });
        _target.SelectedIndex = 0;
        _fast.SetBounds(12, 47, 110, 20);
        _fast.Text = "Fast";
        _balanced.SetBounds(130, 47, 110, 20);
        _balanced.Text = "Balanced";
        _balanced.Checked = true;
        _best.SetBounds(250, 47, 110, 20);
        _best.Text = "Best";
        _optBox.Controls.AddRange(new Control[] { targetLabel, _target, _fast, _balanced, _best });

        _audioBox.SetBounds(10, 422, 400, 96);
        _audioBox.Text = "Audio tracks";
        _audioList.SetBounds(10, 19, 380, 68);
        _audioList.BorderStyle = BorderStyle.FixedSingle;
        _audioList.IntegralHeight = false;
        _audioList.CheckOnClick = true;
        _noAudio.SetBounds(10, 19, 380, 68);
        _noAudio.Text = "No audio tracks";
        _noAudio.Visible = false;
        _audioBox.Controls.AddRange(new Control[] { _audioList, _noAudio });

        _progress.SetBounds(10, 526, 400, 18);

        _status.SetBounds(10, 549, 400, 17);
        _status.AutoEllipsis = true;

        _openFolder.SetBounds(204, 572, 100, 28);
        _openFolder.Text = "Open folder";
        _openFolder.Visible = false;

        _compress.SetBounds(310, 572, 100, 28);
        _compress.Text = "Compress";
        _compress.Enabled = false;

        Controls.AddRange(new Control[]
        {
            _zone, _slider, _selLabel, _infoLabel, _browse,
            _gpuBox, _optBox, _audioBox, _progress, _status, _openFolder, _compress,
        });
        AcceptButton = _compress;

        ResumeLayout(false);
    }

    void WireEvents()
    {
        _zone.DragEnter += (_, e) =>
        {
            if (_cts == null && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.Copy;
                _zone.Hot = true;
            }
        };
        _zone.DragLeave += (_, _) => _zone.Hot = false;
        _zone.DragDrop += async (_, e) =>
        {
            _zone.Hot = false;
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
                await LoadFileAsync(files[0]);
        };
        _zone.Click += async (_, _) => { if (_info == null) await BrowseAsync(); };
        _browse.Click += async (_, _) => await BrowseAsync();

        _slider.RangeChanged += endMoved =>
        {
            UpdateSelectionLabel();
            UpdateIdleStatus();
            RequestPreview(endMoved ? _slider.Upper : _slider.Lower);
        };

        _target.SelectedIndexChanged += (_, _) => UpdateIdleStatus();
        // ItemCheck fires before the checked state changes.
        _audioList.ItemCheck += (_, _) => BeginInvoke(UpdateIdleStatus);

        _compress.Click += async (_, _) => await CompressOrCancelAsync();
        _openFolder.Click += (_, _) =>
        {
            if (_lastOutput != null && File.Exists(_lastOutput))
                Process.Start("explorer.exe", $"/select,\"{_lastOutput}\"");
        };
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_initialFile != null && File.Exists(_initialFile)) _ = LoadFileAsync(_initialFile);
        // Runs in the background so the window opens instantly.
        try
        {
            var gpu = await Task.Run(() => Gpu.DetectAsync());
            _gpuEncoder = gpu.Encoder;
            _gpuLabel.Text = gpu.StatusText;
            _gpuSquare.BackColor = gpu.Available ? Color.FromArgb(0, 160, 0) : Color.Gray;
        }
        catch (Exception ex)
        {
            _gpuLabel.Text = "GPU: none usable, CPU encoding only";
            _status.Text = "FFmpeg could not be unpacked: " + ex.Message;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        _cts?.Cancel(); // stops FFmpeg; temp files are removed as the task unwinds
        base.OnFormClosing(e);
    }

    // ---------------------------------------------------------------- file loading

    async Task BrowseAsync()
    {
        if (_cts != null) return;
        using var dlg = new OpenFileDialog { Title = "Choose a video", Filter = VideoFilter };
        if (dlg.ShowDialog(this) == DialogResult.OK) await LoadFileAsync(dlg.FileName);
    }

    async Task LoadFileAsync(string path)
    {
        if (_cts != null) return;
        _status.Text = "Reading file...";
        MediaInfo info;
        try
        {
            info = await Probe.RunAsync(path);
        }
        catch (Exception ex)
        {
            _status.Text = "Can't open that file: " + ex.Message;
            return;
        }

        _info = info;
        _lastOutput = null;
        _openFolder.Visible = false;
        _progress.Value = 0;

        _zone.SetImage(null);
        _zone.HasFile = true;
        _zone.Cursor = Cursors.Default;

        _slider.MinGap = Math.Min(0.5, info.Duration);
        _slider.Reset(info.Duration);
        _slider.Enabled = true;
        UpdateSelectionLabel();

        _infoLabel.Text = $"{Path.GetFileName(path)} · {Tools.FormatTime(info.Duration)} · " +
                          $"{info.Width}×{info.Height} · {Tools.FormatMB(info.SizeBytes)}";

        _audioList.Items.Clear();
        foreach (var track in info.Audio) _audioList.Items.Add(track, true);
        bool hasAudio = info.Audio.Count > 0;
        _audioList.Visible = hasAudio;
        _noAudio.Visible = !hasAudio;
        _audioBox.Enabled = hasAudio;

        _compress.Enabled = true;
        UpdateIdleStatus();
        RequestPreview(0);
    }

    /// <summary>Shows the frame at <paramref name="time"/>. Only the newest request is kept while one is running.</summary>
    async void RequestPreview(double time)
    {
        _pendingPreview = time;
        if (_previewBusy) return;
        _previewBusy = true;
        try
        {
            while (_pendingPreview is double t && _info is { } info)
            {
                _pendingPreview = null;
                Image? img = null;
                try { img = await Preview.GrabAsync(info, t, _zone.ClientSize); } catch { }
                if (IsDisposed) { img?.Dispose(); return; }
                if (img != null && ReferenceEquals(info, _info)) _zone.SetImage(img);
                else img?.Dispose();
            }
        }
        finally
        {
            _previewBusy = false;
        }
    }

    // ---------------------------------------------------------------- status text

    long TargetBytes => _target.SelectedIndex switch { 1 => 10_000_000, 2 => 50_000_000, _ => 20_000_000 };

    void UpdateSelectionLabel()
    {
        double len = _slider.Upper - _slider.Lower;
        string secs = len < 10 ? $"{len:0.#} s" : $"{Math.Round(len):0} s";
        _selLabel.Text = $"{Tools.FormatTime(_slider.Lower)} – {Tools.FormatTime(_slider.Upper)} ({secs})";
    }

    void UpdateIdleStatus()
    {
        if (_cts != null) return;
        if (_info == null)
        {
            _status.Text = "Drop a video to begin.";
            return;
        }
        if (_lastOutput != null) return; // keep "Done — 18.7 MB" on screen

        double len = _slider.Upper - _slider.Lower;
        int row = Budget.InitialRow(TargetBytes, len, _audioList.CheckedItems.Count > 0);
        _status.Text = row >= Budget.LastRow - 1 ? "Long video — expect very low quality." : "Ready";
    }

    // ---------------------------------------------------------------- compressing

    async Task CompressOrCancelAsync()
    {
        if (_cts != null)
        {
            _compress.Enabled = false;
            _status.Text = "Cancelling...";
            _cts.Cancel();
            return;
        }
        if (_info is not { } info) return;

        // Ask where to save first, so there is no prompt after the wait.
        string output;
        using (var dlg = new SaveFileDialog
        {
            Title = "Save compressed video",
            Filter = "MP4 video (*.mp4)|*.mp4",
            DefaultExt = "mp4",
            AddExtension = true,
            OverwritePrompt = true,
            InitialDirectory = Path.GetDirectoryName(info.Path),
            FileName = Path.GetFileNameWithoutExtension(info.Path) + "_discord.mp4",
        })
        {
            dlg.FileOk += (_, e) =>
            {
                if (!SamePath(dlg.FileName, info.Path)) return;
                MessageBox.Show(this, "That is the original video. Choose a different name.",
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                e.Cancel = true;
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            output = dlg.FileName;
        }

        var mode = _fast.Checked ? SpeedMode.Fast : _best.Checked ? SpeedMode.Best : SpeedMode.Balanced;
        var tracks = _audioList.CheckedItems.Cast<AudioTrack>().Select(t => t.Index).ToList();
        var job = new CompressJob(info, output, _slider.Lower, _slider.Upper, TargetBytes, mode, _gpuEncoder, tracks);

        _lastOutput = null;
        SetBusy(true);
        var progress = new Progress<Prog>(p =>
        {
            if (_cts == null || _cts.IsCancellationRequested) return;
            _status.Text = p.Status;
            _progress.Value = Math.Clamp(p.Percent, 0, 100);
        });

        string finalStatus;
        var cts = _cts!;
        try
        {
            var result = await Compressor.RunAsync(job, progress, cts.Token);
            finalStatus = result.Message;
            if (result.Success) _lastOutput = output;
        }
        catch (OperationCanceledException)
        {
            finalStatus = "Cancelled";
        }
        catch (Exception ex)
        {
            finalStatus = "Failed: " + ex.Message;
        }

        if (IsDisposed) return;
        SetBusy(false);
        _progress.Value = _lastOutput != null ? 100 : 0;
        _openFolder.Visible = _lastOutput != null;
        _status.Text = finalStatus;
    }

    void SetBusy(bool busy)
    {
        if (busy) _cts = new CancellationTokenSource();
        else { _cts?.Dispose(); _cts = null; }

        _compress.Text = busy ? "Cancel" : "Compress";
        _compress.Enabled = true;
        _openFolder.Visible = false;
        _progress.Value = 0;

        _browse.Enabled = !busy;
        _slider.Enabled = !busy;
        _optBox.Enabled = !busy;
        _audioBox.Enabled = !busy && _info is { Audio.Count: > 0 };
    }

    static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
