using System.ComponentModel;
using System.Drawing.Drawing2D;

namespace DiscordVideoCompressor;

/// <summary>The drop target. Before a file loads: a dashed rectangle. After: the still-frame preview.</summary>
sealed class DropZone : Control
{
    Image? _image;
    bool _hot;
    bool _hasFile;

    public DropZone()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    /// <summary>True while a file is being dragged over the zone.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Hot
    {
        get => _hot;
        set { if (_hot != value) { _hot = value; Invalidate(); } }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool HasFile
    {
        get => _hasFile;
        set { _hasFile = value; Invalidate(); }
    }

    public void SetImage(Image? image)
    {
        var old = _image;
        _image = image;
        old?.Dispose();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var border = new Rectangle(0, 0, Width - 1, Height - 1);

        if (_hasFile)
        {
            g.Clear(Color.Black);
            if (_image != null)
            {
                var inner = new Rectangle(1, 1, Width - 2, Height - 2);
                double f = Math.Min((double)inner.Width / _image.Width, (double)inner.Height / _image.Height);
                int w = (int)(_image.Width * f), h = (int)(_image.Height * f);
                g.DrawImage(_image, inner.X + (inner.Width - w) / 2, inner.Y + (inner.Height - h) / 2, w, h);
            }
            using var pen = new Pen(_hot ? SystemColors.Highlight : SystemColors.ControlDark);
            g.DrawRectangle(pen, border);
            return;
        }

        g.Clear(SystemColors.Window);
        TextRenderer.DrawText(g, "Drop a video here\r\nor click to browse", Font, ClientRectangle,
            _hot ? SystemColors.Highlight : SystemColors.GrayText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

        using var p = new Pen(_hot ? SystemColors.Highlight : SystemColors.ControlDark);
        if (!_hot) p.DashStyle = DashStyle.Dash;
        g.DrawRectangle(p, border);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _image?.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A slider with two handles, for picking the trim start and end.</summary>
sealed class RangeSlider : Control
{
    const int HandleW = 9;

    double _max = 1, _lower, _upper = 1;
    int _drag; // 0 none, 1 lower, 2 upper

    public RangeSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    /// <summary>Smallest allowed distance between the handles.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public double MinGap { get; set; }

    public double Lower => _lower;
    public double Upper => _upper;

    /// <summary>Raised while a handle moves. The argument is true when it was the end handle.</summary>
    public event Action<bool>? RangeChanged;

    /// <summary>Sets the length and puts the handles at the very beginning and end.</summary>
    public void Reset(double maximum)
    {
        _max = Math.Max(maximum, 0.001);
        _lower = 0;
        _upper = _max;
        _drag = 0;
        Invalidate();
    }

    int TrackLeft => HandleW / 2;
    int TrackWidth => Math.Max(1, Width - HandleW);

    int XOf(double v) => TrackLeft + (int)Math.Round(v / _max * TrackWidth);
    double VOf(int x) => Math.Clamp((x - TrackLeft) / (double)TrackWidth, 0, 1) * _max;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);

        var track = new Rectangle(TrackLeft, Height / 2 - 3, TrackWidth, 6);
        using (var fill = new SolidBrush(Enabled ? SystemColors.Window : SystemColors.Control))
            g.FillRectangle(fill, track);

        int x1 = XOf(_lower), x2 = XOf(_upper);
        if (Enabled)
            g.FillRectangle(SystemBrushes.Highlight, x1, track.Y, Math.Max(1, x2 - x1), track.Height);
        g.DrawRectangle(SystemPens.ControlDark, track);

        if (!Enabled) return;
        foreach (int x in new[] { x1, x2 })
        {
            var handle = new Rectangle(x - HandleW / 2, 1, HandleW - 1, Height - 3);
            g.FillRectangle(SystemBrushes.Control, handle);
            g.DrawRectangle(SystemPens.ControlDarkDark, handle);
        }
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        base.OnEnabledChanged(e);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;

        int d1 = Math.Abs(e.X - XOf(_lower)), d2 = Math.Abs(e.X - XOf(_upper));
        if (d1 == d2) _drag = e.X > XOf(_upper) ? 2 : (e.X < XOf(_lower) ? 1 : (_lower <= 0 ? 2 : 1));
        else _drag = d1 < d2 ? 1 : 2;
        MoveTo(e.X);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag != 0) MoveTo(e.X);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _drag = 0;
    }

    void MoveTo(int x)
    {
        double v = VOf(x);
        double gap = Math.Min(MinGap, _max);
        if (_drag == 1)
        {
            v = Math.Min(v, _upper - gap);
            if (v == _lower) return;
            _lower = Math.Max(0, v);
        }
        else
        {
            v = Math.Max(v, _lower + gap);
            if (v == _upper) return;
            _upper = Math.Min(_max, v);
        }
        Invalidate();
        RangeChanged?.Invoke(_drag == 2);
    }
}
