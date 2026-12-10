using System.Drawing.Drawing2D;

namespace BlogReader;

/// <summary>Large ribbon button: an icon drawn in code above a one-line caption.</summary>
public sealed class RibbonButton : Button
{
    private readonly Action<Graphics> _paintIcon;
    private Bitmap? _icon;
    private bool _hover;
    private bool _pressed;

    /// <param name="paintIcon">Paints the icon on a 32 x 32 unit canvas.</param>
    public RibbonButton(string text, Action<Graphics> paintIcon)
    {
        _paintIcon = paintIcon;
        Text = text;
        TabStop = false;
        UseMnemonic = false;
        SetStyle(ControlStyles.Selectable, false);
    }

    /// <summary>Icon edge and paddings in device pixels; set by <see cref="Ribbon"/> when it lays out.</summary>
    private int _iconSize = 32, _padTop = 6, _iconTextGap = 3;

    internal void SetMetrics(int iconSize, int padTop, int iconTextGap)
    {
        _iconSize = iconSize;
        _padTop = padTop;
        _iconTextGap = iconTextGap;
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnEnabledChanged(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnEnabledChanged(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? SystemColors.Control);
        var bounds = new Rectangle(0, 0, Width - 1, Height - 1);
        if (Enabled && (_hover || _pressed))
        {
            using var fill = new SolidBrush(_pressed ? Color.FromArgb(204, 228, 247) : Color.FromArgb(229, 241, 251));
            using var border = new Pen(_pressed ? Color.FromArgb(0, 120, 215) : Color.FromArgb(160, 205, 245));
            g.FillRectangle(fill, bounds);
            g.DrawRectangle(border, bounds);
        }

        if (_icon == null || _icon.Width != _iconSize)
        {
            _icon?.Dispose();
            _icon = new Bitmap(_iconSize, _iconSize);
            using var ig = Graphics.FromImage(_icon);
            ig.SmoothingMode = SmoothingMode.AntiAlias;
            ig.PixelOffsetMode = PixelOffsetMode.HighQuality;
            ig.ScaleTransform(_iconSize / 32f, _iconSize / 32f);
            _paintIcon(ig);
        }
        int iconX = (Width - _iconSize) / 2;
        if (Enabled) g.DrawImageUnscaled(_icon, iconX, _padTop);
        else ControlPaint.DrawImageDisabled(g, _icon, iconX, _padTop, Color.Transparent);

        int textTop = _padTop + _iconSize + _iconTextGap;
        TextRenderer.DrawText(g, Text, Font, new Rectangle(0, textTop, Width, Height - textTop),
            Enabled ? SystemColors.ControlText : SystemColors.GrayText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _icon?.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A one-tab ribbon: captioned groups of large buttons (and other controls) under a tab header.
/// Everything is positioned in absolute device pixels by <see cref="Relayout"/>, so a DPI change
/// only needs another call with the new DPI.</summary>
public sealed class Ribbon : Control
{
    private sealed record Item(Control Control, int LogicalWidth);
    private sealed record Group(string Caption, List<Item> Items) { public Rectangle CaptionBounds; public int SeparatorX; }

    private static readonly Color Accent = Color.FromArgb(70, 100, 170);
    private static readonly Color Line = Color.FromArgb(210, 213, 218);

    private readonly string _tabText;
    private readonly List<Group> _groups = new();
    private int _dpi = 96;
    private Rectangle _tabBounds;
    private int _headerBottom;
    private int _contentTop;

    public Ribbon(string tabText)
    {
        _tabText = tabText;
        Dock = DockStyle.Top;
        TabStop = false;
        BackColor = Color.FromArgb(245, 246, 247);
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    /// <summary>Children are placed by <see cref="Relayout"/>, never by WinForms auto scaling.</summary>
    protected override bool ScaleChildren => false;

    public void AddGroup(string caption, params Control[] controls)
    {
        var group = new Group(caption, new List<Item>());
        foreach (var control in controls)
        {
            group.Items.Add(new Item(control, control.Width)); // width as constructed = logical (96 DPI) width
            Controls.Add(control);
        }
        _groups.Add(group);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        base.OnFontChanged(e);
        Relayout(_dpi);
    }

    /// <summary>Positions everything for the given DPI and sets the ribbon height.</summary>
    public void Relayout(int dpi)
    {
        _dpi = dpi;
        int S(int logical) => (int)Math.Round(logical * dpi / 96.0);
        int textHeight = TextRenderer.MeasureText("가Ag", Font).Height;

        int tabHeight = textHeight + S(10);
        _tabBounds = new Rectangle(S(8), 0, TextRenderer.MeasureText(_tabText, Font).Width + S(24), tabHeight);
        _headerBottom = tabHeight;
        _contentTop = tabHeight + S(4);

        int iconSize = S(32);
        int buttonHeight = S(6) + iconSize + S(3) + textHeight + S(5);
        int captionHeight = textHeight + S(4);

        SuspendLayout();
        int x = S(4);
        foreach (var group in _groups)
        {
            int itemX = x + S(4);
            foreach (var item in group.Items)
            {
                if (item.Control is RibbonButton button)
                {
                    button.SetMetrics(iconSize, S(6), S(3));
                    int width = Math.Max(S(60), TextRenderer.MeasureText(button.Text, Font).Width + S(10));
                    button.Bounds = new Rectangle(itemX, _contentTop, width, buttonHeight);
                    itemX += width + S(2);
                }
                else
                {
                    int width = S(item.LogicalWidth);
                    int height = item.Control.GetPreferredSize(Size.Empty).Height;
                    item.Control.Bounds = new Rectangle(itemX + S(4), _contentTop + (buttonHeight - height) / 2, width, height);
                    itemX += width + S(10);
                }
            }
            int groupWidth = itemX + S(2) - x;
            group.CaptionBounds = new Rectangle(x, _contentTop + buttonHeight, groupWidth, captionHeight);
            group.SeparatorX = x + groupWidth;
            x += groupWidth + 1;
        }
        Height = _contentTop + buttonHeight + captionHeight + S(3);
        ResumeLayout(false);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        int S(int logical) => (int)Math.Round(logical * _dpi / 96.0);

        // tab header: the single tab, marked with an accent underline
        TextRenderer.DrawText(g, _tabText, Font, _tabBounds, Accent,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        using (var line = new Pen(Line))
        {
            g.DrawLine(line, 0, _headerBottom, Width, _headerBottom);
            foreach (var group in _groups)
                g.DrawLine(line, group.SeparatorX, _contentTop + S(2), group.SeparatorX, Height - S(6));
            g.DrawLine(line, 0, Height - 1, Width, Height - 1);
        }
        using (var accent = new SolidBrush(Accent))
            g.FillRectangle(accent, _tabBounds.Left + S(6), _headerBottom - S(3) + 1, _tabBounds.Width - S(12), S(3));

        foreach (var group in _groups)
            TextRenderer.DrawText(g, group.Caption, Font, group.CaptionBounds, SystemColors.GrayText,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
    }
}

/// <summary>Ribbon icons, painted on a 32 x 32 unit canvas.</summary>
public static class RibbonIcons
{
    public static void Subscribe(Graphics g)
    {
        using (var path = Rounded(2, 2, 24, 24, 5))
        using (var orange = new SolidBrush(Color.FromArgb(240, 130, 30)))
            g.FillPath(orange, path);
        g.FillEllipse(Brushes.White, 6f, 18f, 4.5f, 4.5f);
        using (var white = new Pen(Color.White, 2.6f))
        {
            g.DrawArc(white, 1f, 13.5f, 13f, 13f, 270, 90);
            g.DrawArc(white, -5f, 7.5f, 25f, 25f, 270, 90);
        }
        using (var green = new SolidBrush(Color.FromArgb(40, 160, 70)))
            g.FillEllipse(green, 17f, 17f, 14f, 14f);
        using var plus = new Pen(Color.White, 2.4f);
        g.DrawLine(plus, 24f, 20.5f, 24f, 27.5f);
        g.DrawLine(plus, 20.5f, 24f, 27.5f, 24f);
    }

    public static void Update(Graphics g)
    {
        var color = Color.FromArgb(30, 130, 200);
        using var pen = new Pen(color, 3.2f);
        using var brush = new SolidBrush(color);
        const float cx = 16f, cy = 16f, r = 10f;
        foreach (float start in new[] { 200f, 20f })
        {
            const float sweep = 125f;
            g.DrawArc(pen, cx - r, cy - r, r * 2, r * 2, start, sweep);
            double a = (start + sweep) * Math.PI / 180;
            float px = cx + r * (float)Math.Cos(a), py = cy + r * (float)Math.Sin(a);
            float tx = -(float)Math.Sin(a), ty = (float)Math.Cos(a); // direction of travel
            float nx = (float)Math.Cos(a), ny = (float)Math.Sin(a);  // radial
            g.FillPolygon(brush, new[]
            {
                new PointF(px + tx * 6.5f, py + ty * 6.5f),
                new PointF(px + nx * 5f, py + ny * 5f),
                new PointF(px - nx * 5f, py - ny * 5f),
            });
        }
    }

    public static void MarkRead(Graphics g)
    {
        using (var paper = new SolidBrush(Color.White))
        using (var edge = new Pen(Color.FromArgb(120, 130, 145), 1.4f))
        {
            g.FillRectangle(paper, 5f, 3f, 18f, 24f);
            g.DrawRectangle(edge, 5f, 3f, 18f, 24f);
        }
        using (var text = new Pen(Color.FromArgb(170, 178, 190), 1.6f))
        {
            g.DrawLine(text, 8.5f, 9f, 19.5f, 9f);
            g.DrawLine(text, 8.5f, 13.5f, 19.5f, 13.5f);
            g.DrawLine(text, 8.5f, 18f, 15f, 18f);
        }
        using var check = new Pen(Color.FromArgb(40, 160, 70), 3.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(check, new[] { new PointF(13.5f, 22f), new PointF(18.5f, 27f), new PointF(28f, 15.5f) });
    }

    public static void Browser(Graphics g)
    {
        using (var sea = new SolidBrush(Color.FromArgb(214, 234, 252)))
            g.FillEllipse(sea, 3f, 3f, 26f, 26f);
        using var pen = new Pen(Color.FromArgb(30, 110, 190), 1.8f);
        g.DrawEllipse(pen, 3f, 3f, 26f, 26f);
        g.DrawEllipse(pen, 10f, 3f, 12f, 26f);
        g.DrawLine(pen, 3f, 16f, 29f, 16f);
        g.DrawLine(pen, 16f, 3f, 16f, 29f);
        g.DrawArc(pen, 5f, -6f, 22f, 16f, 25, 130);
        g.DrawArc(pen, 5f, 22f, 22f, 16f, 205, 130);
    }

    private static GraphicsPath Rounded(float x, float y, float w, float h, float r)
    {
        var path = new GraphicsPath();
        path.AddArc(x, y, r * 2, r * 2, 180, 90);
        path.AddArc(x + w - r * 2, y, r * 2, r * 2, 270, 90);
        path.AddArc(x + w - r * 2, y + h - r * 2, r * 2, r * 2, 0, 90);
        path.AddArc(x, y + h - r * 2, r * 2, r * 2, 90, 90);
        path.CloseFigure();
        return path;
    }
}
