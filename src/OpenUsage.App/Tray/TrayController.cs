using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using OpenUsage.Core.Dashboard;

namespace OpenUsage.App.Tray;

/// Draws the tray icon: a gauge ring, or the most urgent limit's percent left colored by severity.
public static class TrayIconRenderer
{
    public static readonly Color Normal = Color.FromArgb(0x2F, 0xA8, 0x4F);
    public static readonly Color Warning = Color.FromArgb(0xE8, 0xA3, 0x17);
    public static readonly Color Critical = Color.FromArgb(0xE5, 0x48, 0x4D);

    public static Color ColorOf(Severity s) => s switch { Severity.Critical => Critical, Severity.Warning => Warning, _ => Normal };

    public static Icon Render(int? percentLeft, Severity severity, bool dark, int size = 32)
    {
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(Color.Transparent);
            var fg = dark ? Color.White : Color.FromArgb(0x20, 0x20, 0x20);
            if (percentLeft is not { } p)
            {
                using var ring = new Pen(fg, size / 9f);
                var r = new RectangleF(size * 0.14f, size * 0.14f, size * 0.72f, size * 0.72f);
                g.DrawArc(ring, r, 135, 270);
                using var needle = new Pen(ColorOf(Severity.Normal), size / 9f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(needle, size / 2f, size / 2f, size * 0.72f, size * 0.3f);
            }
            else
            {
                var color = ColorOf(severity);
                using var bg = new SolidBrush(color);
                g.FillEllipse(bg, 0, 0, size - 1, size - 1);
                var text = Math.Clamp(p, 0, 100).ToString();
                var fontSize = text.Length >= 3 ? size * 0.36f : size * 0.5f;
                using var font = new Font("Segoe UI", fontSize, FontStyle.Bold, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(Color.White);
                var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                g.DrawString(text, font, brush, new RectangleF(0, 1, size, size), fmt);
            }
        }
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { DestroyIcon(h); }
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr h);
}

/// The notification-area icon: left click toggles the panel, right click shows the menu.
public sealed class TrayController : IDisposable
{
    private readonly NotifyIcon _icon;
    private Icon? _current;
    public event Action? Clicked;
    public event Action? SettingsRequested;
    public event Action? RefreshRequested;
    public event Action? QuitRequested;

    public TrayController()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Open OpenUsage", null, (_, _) => Clicked?.Invoke());
        menu.Items.Add("Refresh", null, (_, _) => RefreshRequested?.Invoke());
        menu.Items.Add("Settings", null, (_, _) => SettingsRequested?.Invoke());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit OpenUsage", null, (_, _) => QuitRequested?.Invoke());
        _icon = new NotifyIcon { ContextMenuStrip = menu, Text = "OpenUsage", Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Clicked?.Invoke(); };
        Update(TrayContent.Empty, dark: true);
    }

    public void Update(TrayContent content, bool dark)
    {
        var item = content.Items.FirstOrDefault();
        var icon = TrayIconRenderer.Render(content.IconPercent, item?.Row.Severity ?? Severity.Normal, dark);
        _icon.Icon = icon;
        _current?.Dispose();
        _current = icon;
        _icon.Text = content.Tooltip();
    }

    public void Notify(string title, string body) => _icon.ShowBalloonTip(8000, title, body, ToolTipIcon.None);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _current?.Dispose();
    }
}
