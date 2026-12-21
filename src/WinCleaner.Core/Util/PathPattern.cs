namespace WinCleaner.Core.Util;

/// <summary>
/// Expands folder patterns like <c>%LocalAppData%\Google\Chrome\User Data\*\Cache</c>.
/// Environment variables are expanded, and <c>*</c> / <c>?</c> may be used in any folder name.
/// Only folders that exist are returned. Junctions and symbolic links are not followed.
/// </summary>
public static class PathPattern
{
    public static IReadOnlyList<string> Expand(string pattern)
    {
        var expanded = Environment.ExpandEnvironmentVariables(pattern);
        if (expanded.Contains('%')) return []; // an unknown variable

        var parts = expanded.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return [];

        // Drive root like "C:".
        var current = new List<string> { parts[0] + "\\" };
        for (int i = 1; i < parts.Length; i++)
        {
            var segment = parts[i];
            var next = new List<string>();
            foreach (var basePath in current)
            {
                if (segment.IndexOfAny(['*', '?']) >= 0)
                {
                    foreach (var d in FileWalker.Directories(new DirectoryInfo(basePath)))
                    {
                        if (System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(segment, d.Name))
                            next.Add(d.FullName);
                    }
                }
                else
                {
                    next.Add(Path.Combine(basePath, segment));
                }
            }
            current = next;
            if (current.Count == 0) break;
        }

        return current
            .Where(p =>
            {
                try
                {
                    var di = new DirectoryInfo(p);
                    return di.Exists && !FileWalker.IsReparsePoint(di);
                }
                catch
                {
                    return false;
                }
            })
            .Select(p => Path.GetFullPath(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
