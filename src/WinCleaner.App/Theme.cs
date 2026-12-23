using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WinCleaner.App;

/// <summary>
/// Light/dark theme on top of WinForms' own dark mode (<see cref="Application.SetColorMode"/>).
/// WinForms themes windows that are created after the mode is set; <see cref="Switch"/> also updates an open one.
/// </summary>
internal static class Theme
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int WmNcActivate = 0x0086;
    private const int LvmGetHeader = 0x101F;

    public static bool IsDark { get; private set; }

    /// <summary>Text color of broken and high-risk rows.</summary>
    public static Color Danger => DangerColor(IsDark);

    /// <summary>Bar next to the current page in the navigation panel.</summary>
    public static Color Accent => IsDark ? Color.LightSkyBlue : Color.FromArgb(0, 95, 184);

    /// <summary>Background of the current page in the navigation panel.</summary>
    public static Color NavSelection => IsDark ? Color.FromArgb(62, 62, 66) : Color.FromArgb(214, 230, 245);

    /// <summary>Purple mark for things that need administrator rights; the same colors as B4-Browse.</summary>
    public static Color AdminAccent => IsDark ? Color.FromArgb(224, 138, 216) : Color.FromArgb(176, 37, 140);

    /// <summary>The half-black, half-white circle for the toolbar button; it suits both themes.</summary>
    public static Image LoadToggleImage()
    {
        using var stream = typeof(Theme).Assembly.GetManifestResourceStream("dark-light.png")!;
        using var image = Image.FromStream(stream);
        return new Bitmap(image); // a copy, because GDI+ needs the stream for as long as the original lives
    }

    /// <summary>Sets the theme for windows created from now on.</summary>
    public static void Apply(bool dark)
    {
        IsDark = dark;
        Application.SetColorMode(dark ? SystemColorMode.Dark : SystemColorMode.Classic);
    }

    /// <summary>Sets the theme and repaints a window that is already open.</summary>
    public static void Switch(Form form, bool dark)
    {
        var oldDanger = Danger;
        Apply(dark);

        int useDark = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(form.Handle, DwmUseImmersiveDarkMode, ref useDark, sizeof(int));
        // The title bar keeps its old color until its active state changes.
        bool active = Form.ActiveForm == form;
        SendMessage(form.Handle, WmNcActivate, active ? 0 : 1, 0);
        SendMessage(form.Handle, WmNcActivate, active ? 1 : 0, 0);
        Update(form, oldDanger);
        form.Invalidate(true);
    }

    private static void Update(Control parent, Color oldDanger)
    {
        foreach (Control c in parent.Controls)
        {
            Update(c, oldDanger);
            if (c is ListView list) UpdateList(list, oldDanger);
            else if (!c.IsHandleCreated) continue;
            else if (c is ComboBox) RecreateHandle(c); // picks its native theme on creation
            else if (c is NavTree)
            {
                c.BackColor = SystemColors.Control; // sends the new colors to the native control
                c.ForeColor = SystemColors.ControlText;
                _ = SetWindowTheme(c.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null);
            }
        }
    }

    /// <summary>
    /// Never recreate the handle of a list or of its parents: that raises ItemChecked, which is saved as the user's choice.
    /// </summary>
    private static void UpdateList(ListView list, Color oldDanger)
    {
        list.BackColor = SystemColors.Window;
        list.ForeColor = SystemColors.WindowText;
        foreach (ListViewItem item in list.Items)
        {
            if (item.ForeColor == oldDanger) item.ForeColor = Danger;
        }
        if (!list.IsHandleCreated) return;
        _ = SetWindowTheme(list.Handle, IsDark ? "DarkMode_Explorer" : "Explorer", null);
        _ = SetWindowTheme(SendMessage(list.Handle, LvmGetHeader, 0, 0), IsDark ? "DarkMode_ItemsView" : "Explorer", null);
    }

    private static Color DangerColor(bool dark) => dark ? Color.LightCoral : Color.DarkRed;

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "RecreateHandle")]
    private static extern void RecreateHandle(Control control);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? subAppName, string? subIdList);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hWnd, int attribute, ref int value, int size);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
}
