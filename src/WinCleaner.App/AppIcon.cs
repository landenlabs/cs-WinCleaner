namespace WinCleaner.App;

/// <summary>The app icon (icon.ico), embedded so that every size is available.</summary>
internal static class AppIcon
{
    public static Icon Value { get; } = Load();

    private static Icon Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("icon.ico")!;
        return new Icon(stream);
    }
}
