using System.Drawing.Drawing2D;

namespace SonicSwitch;

/// <summary>Colors and fonts matching the macOS version (SwiftUI teal tint, system grays).</summary>
static class Theme
{
    public static readonly Color Teal = Color.FromArgb(0, 146, 168);
    public static readonly Color TealHover = Color.FromArgb(0, 128, 148);
    public static readonly Color Orange = Color.FromArgb(255, 149, 0);
    public static readonly Color Green = Color.FromArgb(52, 199, 89);
    public static readonly Color Gray = Color.FromArgb(142, 142, 147);
    public static readonly Color Secondary = Color.FromArgb(110, 110, 115);
    public static readonly Color Window = Color.FromArgb(246, 246, 246);
    public static readonly Color Sidebar = Color.FromArgb(234, 236, 238);
    public static readonly Color Card = Color.White;
    public static readonly Color StatusBar = Color.FromArgb(232, 232, 235);
    public static readonly Color ErrorCard = Color.FromArgb(255, 239, 217);
    public static readonly Color Selection = Color.FromArgb(40, 0, 146, 168);

    static readonly string IconFamily =
        FontFamily.Families.Any(f => f.Name == "Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    public static Font Ui(float size, FontStyle style = FontStyle.Regular) => new("Segoe UI", size, style);
    public static Font Semibold(float size) => new("Segoe UI Semibold", size);
    public static Font Icons(float size) => new(IconFamily, size);

    // Segoe MDL2 / Fluent glyphs, the Windows counterparts of the SF Symbols used on macOS.
    public const string Network = "", Star = "", Edit = "", Trash = "", Shield = "",
        Lock = "", Key = "", Add = "", Bolt = "", Check = "", Warning = "";

    public static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static Label Text(string text, Font font, Color? color = null, int maxWidth = 0) => new()
    {
        Text = text, Font = font, ForeColor = color ?? SystemColors.ControlText, AutoSize = true,
        MaximumSize = new Size(maxWidth, 0), BackColor = Color.Transparent, UseMnemonic = false,
    };

    public static Label Glyph(string glyph, float size, Color color) => new()
    {
        Text = glyph, Font = Icons(size), ForeColor = color, AutoSize = true, BackColor = Color.Transparent,
    };
}

/// <summary>Panel with a rounded filled background, like the macOS cards.</summary>
class Card : Panel
{
    public int Radius { get; set; } = 12;
    public Color Fill { get; set; } = Theme.Card;

    public Card()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
    }

    // Panel places undocked children at (0,0); keep them inside the padding instead.
    protected override void OnControlAdded(ControlEventArgs e)
    {
        base.OnControlAdded(e);
        if (e.Control!.Dock == DockStyle.None) e.Control.Location = new Point(Padding.Left, Padding.Top);
    }

    // Painted as background so transparent children (labels, buttons) show the card fill behind them.
    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.Rounded(new RectangleF(0, 0, Width - 1, Height - 1), LogicalToDeviceUnits(Radius));
        using var brush = new SolidBrush(Fill);
        e.Graphics.FillPath(brush, path);
    }
}

/// <summary>Rounded button: prominent (teal fill) or bordered (light fill), with an optional leading glyph.</summary>
class PillButton : Button
{
    public bool Prominent { get; set; }
    public string Glyph { get; set; } = "";
    bool hover;

    public PillButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
                 | ControlStyles.SupportsTransparentBackColor, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        Font = Theme.Ui(10);
        Height = 34;
    }

    protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var fill = !Enabled ? Color.FromArgb(Prominent ? 120 : 60, Prominent ? Theme.Teal : Theme.Gray)
            : Prominent ? (hover ? Theme.TealHover : Theme.Teal)
            : Color.FromArgb(hover ? 60 : 36, Theme.Gray);
        using (var path = Theme.Rounded(new RectangleF(0, 0, Width - 1, Height - 1), LogicalToDeviceUnits(7)))
        using (var brush = new SolidBrush(fill))
            g.FillPath(brush, path);
        var color = Prominent ? Color.White : Enabled ? SystemColors.ControlText : Theme.Gray;
        var text = TextRenderer.MeasureText(Text, Font);
        using var iconFont = Theme.Icons(Font.Size);
        var icon = Glyph.Length > 0 ? TextRenderer.MeasureText(Glyph, iconFont) : Size.Empty;
        var gap = Glyph.Length > 0 ? LogicalToDeviceUnits(4) : 0;
        var x = (Width - text.Width - icon.Width - gap) / 2;
        if (Glyph.Length > 0)
            TextRenderer.DrawText(g, Glyph, iconFont, new Rectangle(x, 0, icon.Width, Height), color, TextFormatFlags.VerticalCenter);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x + icon.Width + gap, 0, text.Width + 2, Height), color, TextFormatFlags.VerticalCenter);
    }
}

/// <summary>Small colored status dot.</summary>
class Dot : Control
{
    public Color Fill { get; set; } = Theme.Gray;
    public Dot(int size)
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        BackColor = Color.Transparent;
        Size = new Size(size, size);
        Margin = new Padding(0, 6, 8, 0);
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(Fill);
        e.Graphics.FillEllipse(brush, 0, 0, Width - 1, Height - 1);
    }
}
