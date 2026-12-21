using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using WinCleaner.Core.Util;

namespace WinCleaner.App;

/// <summary>
/// Catches unhandled exceptions, saves a report and shows it in a dialog that can be copied.
/// Native crashes (access violations, heap corruption) end the process at once and can't be caught, so
/// each run leaves a marker file; the next start finds it and shows what Windows logged about the crash.
/// Nothing is sent anywhere.
/// </summary>
public static class CrashReporter
{
    private const int MaxReports = 20;

    private static readonly DateTime Started = DateTime.Now;
    private static string _activity = "Starting";
    private static string? _markerPath;
    private static int _showing;

    public static string CrashDirectory => Path.Combine(SystemInfo.AppDataDirectory, "crashes");

    /// <summary>Call once, before any window is created.</summary>
    public static void Install()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => OnUiException(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => OnFatalException(e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Save(BuildReport("Unobserved background error", e.Exception.ToString()));
            e.SetObserved();
        };
    }

    /// <summary>What the app is doing now; included in reports.</summary>
    public static void SetActivity(string activity)
    {
        _activity = activity;
        if (_markerPath is not null) WriteMarker();
    }

    public static string BuildReport(string title, string details)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"WinCleaner error report - {title}");
        sb.AppendLine($"Time:      {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Version:   {typeof(CrashReporter).Assembly.GetName().Version?.ToString(3)}");
        sb.AppendLine($"Windows:   {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($".NET:      {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
        sb.AppendLine($"Admin:     {(SystemInfo.IsElevated() ? "yes" : "no")}");
        sb.AppendLine($"Activity:  {_activity}");
        sb.AppendLine().AppendLine(details.Trim());
        return sb.ToString();
    }

    /// <summary>Saves the report and returns its path, or null when it could not be written.</summary>
    public static string? Save(string report)
    {
        try
        {
            Directory.CreateDirectory(CrashDirectory);
            var path = Path.Combine(CrashDirectory, $"crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.txt");
            File.WriteAllText(path, report);
            foreach (var old in Directory.GetFiles(CrashDirectory, "crash-*.txt").OrderDescending().Skip(MaxReports)) File.Delete(old);
            return path;
        }
        catch
        {
            return null; // the dialog still shows the text
        }
    }

    /// <summary>Saves and shows an error the app survived.</summary>
    public static void Show(IWin32Window? owner, string title, string summary, string details)
    {
        var report = BuildReport(title, details);
        using var dlg = new CrashDialog(title, summary, report, Save(report), offerExit: false);
        dlg.ShowDialog(owner);
    }

    private static void OnUiException(Exception ex)
    {
        var report = BuildReport("Unhandled exception", ex.ToString());
        var saved = Save(report);
        // An error raised while painting can repeat many times; one dialog is enough.
        if (Interlocked.Exchange(ref _showing, 1) == 1) return;
        try
        {
            using var dlg = new CrashDialog("WinCleaner error", "Something went wrong. You can keep using WinCleaner, or exit.", report, saved, offerExit: true);
            if (dlg.ShowDialog() == DialogResult.Abort) Application.Exit();
        }
        finally
        {
            Volatile.Write(ref _showing, 0);
        }
    }

    private static void OnFatalException(object exception)
    {
        var report = BuildReport("Fatal exception", exception.ToString() ?? "Unknown error");
        var saved = Save(report);
        RemoveMarker(); // reported now, so don't report it again at the next start
        // This can be any thread; the clipboard needs an STA thread.
        var thread = new Thread(() =>
        {
            using var dlg = new CrashDialog("WinCleaner has to close", "WinCleaner hit an error it can't recover from.", report, saved, offerExit: false);
            dlg.ShowDialog();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }

    // ---- Crashes that could not be caught ----

    /// <summary>Starts this run's marker and returns a report if an earlier run crashed.</summary>
    public static string? BeginSession()
    {
        string? report = null;
        try
        {
            foreach (var file in Directory.GetFiles(SystemInfo.AppDataDirectory, "running-*.txt"))
            {
                var lines = File.ReadAllLines(file);
                if (lines.Length < 2 || !int.TryParse(Path.GetFileNameWithoutExtension(file)["running-".Length..], out int pid) ||
                    !DateTime.TryParse(lines[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var started))
                {
                    File.Delete(file);
                    continue;
                }
                if (IsRunning(pid)) continue; // another open window
                File.Delete(file);
                // No event means the app was ended on purpose (Task Manager, sign-out), not crashed.
                if (FindCrashEvents("WinCleaner.exe", pid, started) is { } events)
                    report = BuildReport("Crash in the previous session", $"Previous activity: {lines[1]}\r\n\r\n{events}");
            }
        }
        catch
        {
            // Reporting an old crash must never stop the app from starting.
        }

        _markerPath = Path.Combine(SystemInfo.AppDataDirectory, $"running-{Environment.ProcessId}.txt");
        WriteMarker();
        return report;
    }

    public static void EndSession() => RemoveMarker();

    private static bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName.Equals("WinCleaner", StringComparison.OrdinalIgnoreCase);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void WriteMarker()
    {
        try
        {
            File.WriteAllLines(_markerPath!, [Started.ToString("o", CultureInfo.InvariantCulture), _activity.ReplaceLineEndings(" ")]);
        }
        catch
        {
            // Only costs us the report.
        }
    }

    private static void RemoveMarker()
    {
        var path = _markerPath;
        _markerPath = null;
        try
        {
            if (path is not null) File.Delete(path);
        }
        catch
        {
            // Cleaned up at the next start.
        }
    }

    /// <summary>
    /// Returns what Windows logged when a process crashed: the "Application Error" event (faulting module and
    /// exception code) and the ".NET Runtime" event (managed stack). Null when there is none.
    /// </summary>
    public static string? FindCrashEvents(string exeName, int pid, DateTime since)
    {
        try
        {
            using var log = new EventLog("Application");
            var entries = log.Entries;
            EventLogEntry? crash = null;
            var runtime = new List<EventLogEntry>();
            for (int i = entries.Count - 1, seen = 0; i >= 0 && seen < 5000; i--, seen++)
            {
                var e = entries[i];
                if (e.TimeWritten < since.AddSeconds(-2)) break;
                int id = (int)(e.InstanceId & 0xFFFF);
                if (id == 1000 && e.Source == "Application Error" && IsProcess(e.ReplacementStrings, pid)) crash = e;
                else if (id is 1025 or 1026 && e.Source == ".NET Runtime" && e.Message.Contains(exeName, StringComparison.OrdinalIgnoreCase)) runtime.Add(e);
            }
            if (crash is null) return null;
            var sb = new StringBuilder().AppendLine("Windows event log (Application Error):").AppendLine(crash.Message.Trim());
            foreach (var e in runtime.Where(e => Math.Abs((e.TimeWritten - crash.TimeWritten).TotalSeconds) <= 10))
                sb.AppendLine().AppendLine("Windows event log (.NET Runtime):").AppendLine(e.Message.Trim());
            return sb.ToString();
        }
        catch
        {
            return null; // log not readable
        }
    }

    private static bool IsProcess(string[] values, int pid)
    {
        if (values.Length < 9) return false;
        var text = values[8];
        return text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? int.TryParse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int hex) && hex == pid
            : int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out hex) && hex == pid;
    }
}
