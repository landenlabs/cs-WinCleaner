using System.Diagnostics;

namespace WinCleaner.Core.Util;

/// <summary>Finds programs that should be closed before their files are cleaned.</summary>
public static class RunningApps
{
    /// <summary>JetBrains IDEs and Android Studio.</summary>
    public static readonly (string Process, string Name)[] Ides =
    [
        ("studio64", "Android Studio"), ("idea64", "IntelliJ IDEA"), ("pycharm64", "PyCharm"), ("webstorm64", "WebStorm"),
        ("rider64", "Rider"), ("clion64", "CLion"), ("goland64", "GoLand"), ("datagrip64", "DataGrip"),
        ("phpstorm64", "PhpStorm"), ("rubymine64", "RubyMine"), ("rustrover64", "RustRover"),
    ];

    /// <summary>Returns the names of the given programs that are running.</summary>
    public static IReadOnlyList<string> Find(IEnumerable<(string Process, string Name)> apps)
    {
        var found = new List<string>();
        foreach (var (process, name) in apps)
        {
            var running = Process.GetProcessesByName(process);
            foreach (var p in running) p.Dispose();
            if (running.Length > 0) found.Add(name);
        }
        return found;
    }
}
