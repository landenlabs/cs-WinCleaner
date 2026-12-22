using System.Runtime.InteropServices;

namespace WinCleaner.App;

/// <summary>
/// A TabControl that shows the active tab's name in bold with a colored line under it, in both themes.
/// It paints over the native tab, because owner-drawn tabs lose their Windows theme (white borders in dark mode).
/// </summary>
internal sealed class ThemedTabControl : TabControl
{
    private const int WmPaint = 0x000F;

    private Font? _boldFont;

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == WmPaint && SelectedIndex >= 0) DrawActiveTab();
    }

    private void DrawActiveTab()
    {
        var tab = GetTabRect(SelectedIndex);
        var inner = Rectangle.Inflate(tab, -LogicalToDeviceUnits(3), -LogicalToDeviceUnits(3));
        if (inner.Width <= 0 || inner.Height <= 0) return;

        using var g = CreateGraphics();
        var hdc = g.GetHdc();
        int color = GetPixel(hdc, inner.Left, inner.Top); // the tab's own background, left of its text
        g.ReleaseHdc(hdc);
        if (color == -1) return; // scrolled out of view
        var background = ColorTranslator.FromWin32(color);

        using (var brush = new SolidBrush(background)) g.FillRectangle(brush, inner);
        // Windows sizes the tabs for the normal font; their side padding leaves room for bold.
        TextRenderer.DrawText(g, SelectedTab!.Text, _boldFont ??= new Font(Font, FontStyle.Bold), tab, SystemColors.ControlText, background,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);

        int height = LogicalToDeviceUnits(3);
        using var line = new SolidBrush(Theme.IsDark ? Color.LightSkyBlue : Color.FromArgb(0, 95, 184));
        g.FillRectangle(line, inner.Left, inner.Bottom - height + 1, inner.Width, height);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _boldFont?.Dispose();
        _boldFont = null;
        base.OnFontChanged(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _boldFont?.Dispose();
        _boldFont = null;
        base.Dispose(disposing);
    }

    [DllImport("gdi32.dll")]
    private static extern int GetPixel(IntPtr hdc, int x, int y);
}
