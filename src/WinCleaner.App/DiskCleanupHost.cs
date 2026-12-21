using System.Diagnostics;
using System.Text;
using System.Text.Json;
using WinCleaner.Core.Modules.DiskCleanup;

namespace WinCleaner.App;

/// <summary>
/// Runs the Disk Cleanup handlers in a second WinCleaner process. The handlers are native code from Windows and
/// other vendors; when one crashes it takes its whole process down. Here that is only the worker: the handler
/// that was running is reported and a new worker carries on with the next one.
/// </summary>
public static class DiskCleanupHost
{
    public const string WorkerArgument = "--disk-cleanup-worker";

    private static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(5);

    /// <summary>One line of worker output.</summary>
    public sealed class Message
    {
        public string? Start { get; set; }

        /// <summary>The call about to be made into the current handler.</summary>
        public string? Step { get; set; }

        public int Index { get; set; }

        public int Total { get; set; }

        public DiskCleanupItem? Item { get; set; }

        public bool Done { get; set; }
    }

    public sealed record ScanResult(IReadOnlyList<DiskCleanupItem> Items, IReadOnlyList<string> Crashes);

    public static async Task<ScanResult> ScanAsync(string drive, IProgress<string>? progress, CancellationToken ct, string? workerExe = null)
    {
        workerExe ??= Environment.ProcessPath!;
        var items = new List<DiskCleanupItem>();
        var crashes = new List<string>();
        string? after = null;
        while (true)
        {
            var (done, current, failure) = await RunWorkerAsync(workerExe, drive, after, items, progress, ct);
            if (done) return new ScanResult(items, crashes);
            if (current is null) throw new InvalidOperationException("The Disk Cleanup worker stopped before it asked any handler.\n" + failure);

            items.Add(new DiskCleanupItem { KeyName = current, DisplayName = current, ShownByDiskCleanup = false, Note = "Handler crashed" });
            crashes.Add($"Disk Cleanup handler \"{current}\" crashed.\nHandler: {DiskCleanupScanner.DescribeHandler(current)}\n{failure}");
            after = current;
        }
    }

    private static async Task<(bool Done, string? Current, string Failure)> RunWorkerAsync(
        string exe, string drive, string? after, List<DiskCleanupItem> items, IProgress<string>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add(WorkerArgument);
        psi.ArgumentList.Add(drive);
        if (after is not null) psi.ArgumentList.Add(after);

        var started = DateTime.Now;
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the Disk Cleanup worker");
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        // Closing the worker's input asks it to stop; a handler that ignores that is ended after a few seconds.
        using var registration = ct.Register(() => _ = StopAsync(process));

        bool done = false;
        string? current = null, step = null;
        while (!done && await process.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line)
        {
            Message? message;
            try
            {
                message = JsonSerializer.Deserialize<Message>(line);
            }
            catch (JsonException)
            {
                continue; // text printed by a handler
            }
            if (message?.Start is { } name)
            {
                current = name;
                step = null;
                progress?.Report($"Disk Cleanup: asking \"{name}\" ({message.Index} of {message.Total})...");
            }
            else if (message?.Step is { } nextStep)
            {
                step = nextStep;
            }
            else if (message?.Item is { } item)
            {
                items.Add(item);
            }
            done = message?.Done == true;
        }

        if (done || ct.IsCancellationRequested) await StopAsync(process);
        else await process.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        if (done) return (true, null, "");

        var text = new StringBuilder($"During: {step ?? "start"}\nWorker exit code: 0x{process.ExitCode:X8}{Meaning(process.ExitCode)}\n");
        var errors = (await stderr).Trim();
        if (errors.Length > 0) text.Append('\n').Append(errors).Append('\n');
        // Windows can log the crash a moment after the process ends.
        string? events = null;
        for (int i = 0; i < 6 && events is null; i++)
        {
            if (i > 0) await Task.Delay(400, ct);
            events = await Task.Run(() => CrashReporter.FindCrashEvents(Path.GetFileName(exe), process.Id, started), ct);
        }
        text.Append('\n').Append(events ?? "Windows logged no crash event for the worker.");
        return (false, current, text.ToString());
    }

    private static async Task StopAsync(Process process)
    {
        try
        {
            process.StandardInput.Close();
            using var timeout = new CancellationTokenSource(StopGrace);
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        catch
        {
            // Already gone.
        }
    }

    private static string Meaning(int exitCode) => unchecked((uint)exitCode) switch
    {
        0xC0000005 => " (access violation)",
        0xC0000374 => " (heap corruption)",
        0xC0000409 => " (stack buffer overrun or fail-fast)",
        0xC00000FD => " (stack overflow)",
        0xC0000135 => " (DLL not found)",
        0xE0434352 => " (.NET exception)",
        0xE06D7363 => " (C++ exception)",
        _ => "",
    };

    /// <summary>Entry point of the worker process.</summary>
    public static int RunWorker(string[] args)
    {
        try
        {
            using var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            using var cts = new CancellationTokenSource();
            // Input closes when the app cancels, and also when the app itself is gone.
            new Thread(() =>
            {
                using (var input = Console.OpenStandardInput())
                {
                    while (input.ReadByte() >= 0) { }
                }
                cts.Cancel();
            }) { IsBackground = true }.Start();

            void Send(Message m) => output.WriteLine(JsonSerializer.Serialize(m));
            DiskCleanupScanner.ScanAsync(args[1], args.Length > 2 ? args[2] : null,
                (name, index, total) => Send(new Message { Start = name, Index = index, Total = total }),
                step => Send(new Message { Step = step }), item => Send(new Message { Item = item }), cts.Token).GetAwaiter().GetResult();
            Send(new Message { Done = true });
            return 0;
        }
        catch (OperationCanceledException)
        {
            return 2;
        }
        catch (Exception ex)
        {
            using var error = new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false));
            error.WriteLine(ex);
            return 1;
        }
    }
}
