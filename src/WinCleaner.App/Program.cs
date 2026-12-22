using WinCleaner.Core.State;

namespace WinCleaner.App;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == DiskCleanupHost.WorkerArgument) return DiskCleanupHost.RunWorker(args);

        ApplicationConfiguration.Initialize();
        CrashReporter.Install();
        var state = AppState.Load();
        Theme.Apply(state.DarkTheme); // before any window is created
        var previousCrash = CrashReporter.BeginSession();
        if (previousCrash is not null)
        {
            using var dlg = new CrashDialog("WinCleaner crashed last time",
                "The previous WinCleaner session ended in a crash. This is what Windows recorded about it.",
                previousCrash, CrashReporter.Save(previousCrash), offerExit: false);
            dlg.ShowDialog();
        }
        Application.Run(new MainForm(state));
        CrashReporter.EndSession();
        return 0;
    }
}
