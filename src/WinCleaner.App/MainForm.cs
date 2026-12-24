using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using WinCleaner.Core;
using WinCleaner.Core.Modules.BuildOutput;
using WinCleaner.Core.Modules.Chrome;
using WinCleaner.Core.Modules.EnvironmentVars;
using WinCleaner.Core.Modules.IdeVersions;
using WinCleaner.Core.Modules.PythonInstalls;
using WinCleaner.Core.Modules.RegistryLeftovers;
using WinCleaner.Core.Modules.Shortcuts;
using WinCleaner.Core.Modules.Startup;
using WinCleaner.Core.Modules.StoreApps;
using WinCleaner.Core.Modules.Taskbar;
using WinCleaner.Core.Modules.TempFiles;
using WinCleaner.Core.State;
using WinCleaner.Core.Util;

namespace WinCleaner.App;

public sealed class MainForm : Form
{
    private static readonly (string Text, int Hours)[] AgeChoices =
    [
        ("Any age", 0), ("1 hour", 1), ("24 hours", 24), ("3 days", 72), ("7 days", 168), ("30 days", 720),
    ];

    private readonly AppState _state;
    private readonly bool _elevated = SystemInfo.IsElevated();
    private readonly NavTree _nav;
    private readonly Panel _pageHost = new() { Dock = DockStyle.Fill };
    private readonly Dictionary<NavPage, Panel> _pages = [];
    private readonly Label _adminLegend;
    private readonly ToolStripButton _elevateButton;
    private readonly List<ModulePanel> _panels = [];
    private readonly DiskCleanupPanel _diskCleanupPanel;
    private readonly TaskbarPanel _taskbarPanel = new();

    private readonly ToolStripButton _scanButton;
    private readonly ToolStripButton _scanAllButton;
    private readonly ToolStripButton _cleanButton;
    private readonly ToolStripButton _cancelButton;
    private readonly ToolStripComboBox _ageCombo;
    private readonly ToolStripStatusLabel _statusLabel;
    private readonly ToolStripStatusLabel _selectionLabel;
    private readonly ToolStripProgressBar _progressBar;
    private readonly List<ToolStripItem> _busyDisabled = [];

    private CancellationTokenSource? _cts;
    private bool _shown;

    public MainForm(AppState state)
    {
        _state = state;

        Text = "WinCleaner" + (_elevated ? " (Administrator)" : "");
        Width = 1200;
        Height = 780;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9F);
        Icon = AppIcon.Value;

        // Toolbar
        var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2), ImageScalingSize = new Size(20, 20) };
        _scanButton = new ToolStripButton("Scan", null, async (_, _) => await ScanCurrentAsync()) { ToolTipText = "Scan the current page (F5)" };
        _scanAllButton = new ToolStripButton("Scan all", null, async (_, _) => await ScanAllAsync()) { ToolTipText = "Scan every page" };
        _cleanButton = new ToolStripButton("Clean selected", null, async (_, _) => await CleanAsync()) { Font = new Font(Font, FontStyle.Bold) };
        _cancelButton = new ToolStripButton("Cancel", null, (_, _) => _cts?.Cancel()) { Enabled = false };
        var selectAll = new ToolStripButton("Select all", null, (_, _) => CurrentPanel?.SetAllChecked(true));
        var selectNone = new ToolStripButton("Select none", null, (_, _) => CurrentPanel?.SetAllChecked(false));
        _ageCombo = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = 90 };
        foreach (var (t, _) in AgeChoices) _ageCombo.Items.Add(t);
        _ageCombo.SelectedIndex = Math.Max(0, Array.FindIndex(AgeChoices, a => a.Hours == _state.MinFileAgeHours));
        _ageCombo.SelectedIndexChanged += (_, _) =>
        {
            _state.MinFileAgeHours = AgeChoices[_ageCombo.SelectedIndex].Hours;
            SaveState();
        };
        var backups = new ToolStripButton("Backups", null, (_, _) =>
            ExplorerWindow.OpenFolder(this, SystemInfo.BackupDirectory))
        {
            Alignment = ToolStripItemAlignment.Right,
            ToolTipText = "Open the folder with backups of environment, startup, registry, scheduled task and service changes, and removed shortcuts",
        };
        var elevate = new ToolStripButton("Restart as administrator", null, (_, _) => RestartElevated())
        {
            Alignment = ToolStripItemAlignment.Right,
            Visible = !_elevated,
            ToolTipText = "Needed for some or all items on the pages with a purple dot",
        };

        var settings = new ToolStripButton("Settings", null, async (_, _) => await ShowSettingsAsync())
        {
            Alignment = ToolStripItemAlignment.Right,
            ToolTipText = "Choose folders to check for broken shortcuts and build output",
        };

        var about = new ToolStripButton("About", null, (_, _) =>
        {
            using var dlg = new AboutForm();
            dlg.ShowDialog(this);
        })
        {
            Alignment = ToolStripItemAlignment.Right,
            ToolTipText = "Version, copyright, license, privacy policy and links (F1)",
        };

        var theme = new ToolStripButton("Dark / light theme", Theme.LoadToggleImage(), (_, _) =>
        {
            _state.DarkTheme = !_state.DarkTheme;
            Theme.Switch(this, _state.DarkTheme);
            UpdateAdminColors();
            SaveState();
        })
        {
            Alignment = ToolStripItemAlignment.Right,
            DisplayStyle = ToolStripItemDisplayStyle.Image,
            ToolTipText = "Switch between dark and light theme",
        };

        tools.Items.AddRange(
        [
            _scanButton, _scanAllButton, new ToolStripSeparator(), _cleanButton, _cancelButton, new ToolStripSeparator(),
            selectAll, selectNone, new ToolStripSeparator(), new ToolStripLabel("Keep temp files newer than:"), _ageCombo,
            about, theme, settings, elevate, backups,
        ]);
        _busyDisabled.AddRange([_scanButton, _scanAllButton, _cleanButton, selectAll, selectNone, _ageCombo, elevate, settings]);

        // One page per module. Add new modules here.
        ICleanerModule[] modules =
        [
            new TempFilesModule(), new ChromeDeepCleanModule(), new EnvironmentModule(), new StoreAppsModule(), new StartupModule(), new RegistryLeftoversModule(), new ShortcutsModule(),
            new IdeVersionsModule(), new PythonInstallsModule(), new BuildOutputModule(),
        ];
        foreach (var module in modules)
        {
            var panel = new ModulePanel(module, _state);
            panel.SelectionChanged += (_, _) => UpdateSelectionLabel();
            panel.ShowAllChanged += async (_, _) => await ScanAsync(panel);
            _panels.Add(panel);
        }

        // Read-only status page: what Windows Disk Cleanup (cleanmgr.exe) would remove.
        _diskCleanupPanel = new DiskCleanupPanel(_elevated);
        _diskCleanupPanel.DriveChanged += async (_, _) => await ScanDiskCleanupAsync();

        // Navigation on the left, the current page on the right.
        _nav = new NavTree(_elevated) { Dock = DockStyle.Fill, Font = new Font("Segoe UI", 10F) };
        _nav.AddCategory("Clean", [.. _panels.Where(p => !p.Module.ReportOnly).Select(p => new NavPage(p.Module.Title, p, p.Module.AdminNote))]);
        _nav.AddCategory("Status",
        [
            new NavPage("Disk Cleanup", _diskCleanupPanel, "the \"Clean up system files\" list"),
            new NavPage("Taskbar", _taskbarPanel, null), // read-only list of what is on the taskbar
            .. _panels.Where(p => p.Module.ReportOnly).Select(p => new NavPage(p.Module.Title, p, p.Module.AdminNote)),
        ]);
        _adminLegend = new Label
        {
            Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(30), TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(LogicalToDeviceUnits(6), 0, 0, 0), Text = "\u25CF Needs administrator",
        };
        var navPanel = new Panel { Dock = DockStyle.Left, Width = LogicalToDeviceUnits(220) };
        navPanel.Controls.Add(_nav);
        navPanel.Controls.Add(_adminLegend);
        _elevateButton = elevate;

        _nav.PageChanged += async (_, _) =>
        {
            ShowCurrentPage();
            UpdateSelectionLabel();
            _cleanButton.Enabled = _cts is null && CurrentPanel is { Module.ReportOnly: false };
            if (_cts is not null || !_shown) return;
            if (CurrentPanel is { HasScanned: false } p) await ScanAsync(p);
            else if (OnDiskCleanupPage && !_diskCleanupPanel.HasScanned) await ScanDiskCleanupAsync();
            else if (OnTaskbarPage && !_taskbarPanel.HasScanned) await ScanTaskbarAsync();
        };

        // Status bar
        var status = new StatusStrip();
        _statusLabel = new ToolStripStatusLabel("Ready") { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _selectionLabel = new ToolStripStatusLabel("");
        _progressBar = new ToolStripProgressBar { Style = ProgressBarStyle.Marquee, Visible = false, Width = 160 };
        status.Items.AddRange([_statusLabel, _progressBar, _selectionLabel]);

        Controls.Add(_pageHost);
        Controls.Add(navPanel);
        Controls.Add(tools);
        Controls.Add(status);

        KeyPreview = true;
        KeyDown += async (_, e) =>
        {
            if (e.KeyCode == Keys.F5 && _cts is null) await ScanCurrentAsync();
            else if (e.KeyCode == Keys.F1) about.PerformClick();
            else if (e.KeyCode == Keys.Tab && e.Control)
            {
                e.Handled = e.SuppressKeyPress = true;
                _nav.MovePage(e.Shift ? -1 : 1);
            }
        };
        _nav.SelectFirstPage(); // raises no event until the window exists
        ShowCurrentPage();
        Shown += async (_, _) =>
        {
            _shown = true;
            await ScanAsync(CurrentPanel);
        };
        FormClosing += OnClosing;
    }

    private ModulePanel? CurrentPanel => _nav.CurrentPage?.Content as ModulePanel;

    private bool OnDiskCleanupPage => _nav.CurrentPage?.Content == _diskCleanupPanel;

    private bool OnTaskbarPage => _nav.CurrentPage?.Content == _taskbarPanel;

    private void ShowCurrentPage()
    {
        if (_nav.CurrentPage is not { } current) return;
        if (!_pages.TryGetValue(current, out var page))
        {
            page = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4), Visible = false };
            page.Controls.Add(current.Content);
            _pages.Add(current, page);
            _pageHost.Controls.Add(page);
        }
        // Hidden pages aren't laid out. Size this one first, because its panel places its splitter when it loads.
        page.Bounds = _pageHost.ClientRectangle;
        page.Visible = true;
        foreach (var other in _pages.Values)
        {
            if (other != page) other.Visible = false;
        }
        UpdateAdminColors();
    }

    /// <summary>Colors the legend, and the restart button while the current page needs administrator rights.</summary>
    private void UpdateAdminColors()
    {
        _adminLegend.ForeColor = Theme.AdminAccent;
        _elevateButton.ForeColor = _nav.CurrentPage?.AdminNote is null ? Color.Empty : Theme.AdminAccent;
    }

    private Task ScanCurrentAsync() =>
        OnDiskCleanupPage ? ScanDiskCleanupAsync() : OnTaskbarPage ? ScanTaskbarAsync() : ScanAsync(CurrentPanel);

    private async Task ShowSettingsAsync()
    {
        using (var dlg = new SettingsForm(_state))
        {
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
        }
        SaveState();
        foreach (var panel in _panels.Where(p => p.Module is ShortcutsModule or BuildOutputModule or PythonInstallsModule))
        {
            panel.InvalidateScan();
            if (CurrentPanel == panel) await ScanAsync(panel);
        }
    }

    private async Task ScanTaskbarAsync()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        SetBusy(true, "Reading the taskbar...");
        try
        {
            var progress = new Progress<string>(s => _statusLabel.Text = s);
            var items = await TaskbarScanner.ScanAsync(progress, _cts.Token);
            _taskbarPanel.SetItems(items);
            _statusLabel.Text = $"Taskbar: {items.Count} items (" +
                string.Join(", ", items.GroupBy(i => i.Type).Select(g => $"{g.Key}: {g.Count()}")) + ")";
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = "Scan cancelled";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Scan failed";
            CrashReporter.Show(this, "Scan failed", ex.Message, ex.ToString());
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            UpdateSelectionLabel();
        }
    }

    private async Task ScanDiskCleanupAsync()
    {
        if (_cts is not null) return;
        _cts = new CancellationTokenSource();
        SetBusy(true, "Asking Disk Cleanup handlers (Windows Update Cleanup can take a few minutes)...");
        var sw = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<string>(s => _statusLabel.Text = s);
            var result = await DiskCleanupHost.ScanAsync(_diskCleanupPanel.Drive, progress, _cts.Token);
            _diskCleanupPanel.SetItems(result.Items);
            _statusLabel.Text = $"Disk Cleanup: {Format.Bytes(_diskCleanupPanel.ShownBytes)} on {_diskCleanupPanel.Drive} ({sw.Elapsed.TotalSeconds:0.0} s)";
            if (result.Crashes.Count > 0)
            {
                CrashReporter.Show(this, "Disk Cleanup handler crashed",
                    $"{result.Crashes.Count} Disk Cleanup handler(s) crashed while being asked for their size. The other results are complete.",
                    string.Join("\n\n----------------\n\n", result.Crashes));
            }
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = "Scan cancelled";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Scan failed";
            CrashReporter.Show(this, "Scan failed", ex.Message, ex.ToString());
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            UpdateSelectionLabel();
        }
    }

    private CleanerContext NewContext(ModulePanel panel) => new()
    {
        MinFileAge = TimeSpan.FromHours(_state.MinFileAgeHours),
        IsElevated = _elevated,
        ShowAll = panel.ShowAll,
        BackupDirectory = SystemInfo.BackupDirectory,
        ShortcutFolders = _state.ShortcutFolders,
        ShortcutSubfolders = _state.ShortcutSubfolders,
        ProjectFolders = _state.ProjectFolders,
    };

    private void SetBusy(bool busy, string? text = null)
    {
        foreach (var item in _busyDisabled) item.Enabled = !busy;
        foreach (var panel in _panels) panel.SetBusy(busy);
        CrashReporter.SetActivity(busy && text is not null ? text : "Idle");
        _cleanButton.Enabled = !busy && CurrentPanel is { Module.ReportOnly: false }; // the other pages are status only
        _cancelButton.Enabled = busy;
        _progressBar.Visible = busy;
        UseWaitCursor = busy;
        if (text is not null) _statusLabel.Text = text;
    }

    private async Task ScanAsync(ModulePanel? panel)
    {
        if (panel is null || _cts is not null) return;
        _cts = new CancellationTokenSource();
        SetBusy(true, $"Scanning {panel.Module.Title}...");
        var sw = Stopwatch.StartNew();
        try
        {
            var progress = new Progress<string>(s => _statusLabel.Text = s);
            var groups = await panel.Module.ScanAsync(NewContext(panel), progress, _cts.Token);
            panel.SetGroups(groups);
            var found = groups.Where(g => g.Entries.Count > 0 && !g.InfoOnly).ToList();
            _statusLabel.Text = panel.Module.ReportOnly
                ? $"{panel.Module.Title}: listed {groups.Sum(g => g.Entries.Count)} items ({sw.Elapsed.TotalSeconds:0.0} s)"
                : panel.Module.ReportsSize
                ? $"{panel.Module.Title}: found {Format.Bytes(found.Sum(g => g.TotalBytes))} in {found.Count} groups ({sw.Elapsed.TotalSeconds:0.0} s)"
                : $"{panel.Module.Title}: found {found.Sum(g => g.Entries.Count)} items in {found.Count} groups ({sw.Elapsed.TotalSeconds:0.0} s)";
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = "Scan cancelled";
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Scan failed";
            CrashReporter.Show(this, "Scan failed", ex.Message, ex.ToString());
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
            UpdateSelectionLabel();
        }
    }

    private async Task ScanAllAsync()
    {
        foreach (var panel in _panels)
        {
            await ScanAsync(panel);
        }
        await ScanTaskbarAsync();
        await ScanDiskCleanupAsync();
    }

    private async Task CleanAsync()
    {
        var panel = CurrentPanel;
        if (panel is null || _cts is not null) return;
        if (!panel.HasScanned)
        {
            await ScanAsync(panel);
            return;
        }

        var groups = panel.CheckedGroups();
        if (groups.Count == 0)
        {
            MessageBox.Show(this, "Nothing is selected. Check one or more groups first.", "WinCleaner", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!Confirm(panel.Module, groups)) return;

        _cts = new CancellationTokenSource();
        SetBusy(true, $"Cleaning {panel.Module.Title}...");
        IReadOnlyDictionary<string, CleanResult>? results = null;
        try
        {
            var progress = new Progress<string>(s => _statusLabel.Text = s);
            results = await panel.Module.CleanAsync(groups, NewContext(panel), progress, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            _statusLabel.Text = "Cleaning cancelled";
        }
        catch (Exception ex)
        {
            CrashReporter.Show(this, "Cleaning failed", ex.Message, ex.ToString());
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            SetBusy(false);
        }

        if (results is not null)
        {
            var total = new CleanResult();
            foreach (var g in groups)
            {
                if (!results.TryGetValue(g.Id, out var r)) continue;
                total.Add(r);
                if (r.ItemsRemoved > 0) _state.RecordClean(panel.Module.Id, g, r);
            }
            _state.AddLog(new CleanupLogRecord
            {
                WhenUtc = DateTime.UtcNow, Module = panel.Module.Id, Groups = groups.Count,
                BytesFreed = total.BytesFreed, ItemsRemoved = total.ItemsRemoved, ItemsFailed = total.ItemsFailed,
            });
            SaveState();
            ShowResults(panel.Module, total);
        }

        await ScanAsync(panel);
    }

    private bool Confirm(ICleanerModule module, IReadOnlyList<CleanupGroup> groups)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Clean these {groups.Count} groups in {module.Title}?").AppendLine();
        foreach (var g in groups)
        {
            var items = g.Entries.Count(e => e.Included);
            sb.Append("  - ").Append(g.Name).Append(": ");
            sb.AppendLine(module.ReportsSize && g.IncludedFiles > 0 ? $"{Format.Bytes(g.IncludedBytes)} ({g.IncludedFiles:N0} files)" : $"{items} item(s)");
        }
        sb.AppendLine();

        var risky = groups.Where(g => g.Risk >= RiskLevel.Medium).ToList();
        if (risky.Count > 0)
        {
            sb.AppendLine("Review first: " + string.Join(", ", risky.Select(g => g.Name)) + ".");
        }
        sb.AppendLine(module.ReportsSize
            ? "Deleted files do not go to the Recycle Bin."
            : module is ShortcutsModule
                ? $"A copy of each shortcut is saved in {SystemInfo.BackupDirectory}."
                : $"A backup of every change is saved in {SystemInfo.BackupDirectory}.");

        var warning = module.GetCleanWarning(groups);
        if (warning is not null) sb.AppendLine().AppendLine(warning);

        var icon = warning is not null || groups.Any(g => g.Risk == RiskLevel.High) ? MessageBoxIcon.Warning : MessageBoxIcon.Question;
        return MessageBox.Show(this, sb.ToString(), "Confirm cleanup", MessageBoxButtons.OKCancel, icon, MessageBoxDefaultButton.Button2) == DialogResult.OK;
    }

    private void ShowResults(ICleanerModule module, CleanResult total)
    {
        var summary = module.ReportsSize
            ? $"Freed {Format.Bytes(total.BytesFreed)}. Removed {total.ItemsRemoved:N0} items."
            : $"Removed {total.ItemsRemoved:N0} items.";
        if (total.ItemsFailed > 0) summary += $" {total.ItemsFailed:N0} items were skipped (in use or access denied).";
        _statusLabel.Text = summary;

        if (total.Errors.Count == 0)
        {
            MessageBox.Show(this, summary, "Cleanup finished", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        using var dlg = new Form
        {
            Text = "Cleanup finished",
            Width = 900,
            Height = 500,
            StartPosition = FormStartPosition.CenterParent,
            MinimizeBox = false,
            ShowInTaskbar = false,
        };
        var label = new Label { Dock = DockStyle.Top, Height = 40, Padding = new Padding(8), Text = summary, UseMnemonic = false };
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            Font = new Font("Consolas", 9F), Text = string.Join(Environment.NewLine, total.Errors),
        };
        var ok = new Button { Text = "OK", Dock = DockStyle.Bottom, Height = 32, DialogResult = DialogResult.OK };
        dlg.Controls.Add(box);
        dlg.Controls.Add(label);
        dlg.Controls.Add(ok);
        dlg.AcceptButton = ok;
        dlg.ShowDialog(this);
    }

    private void UpdateSelectionLabel()
    {
        var panel = CurrentPanel;
        if (panel is null || !panel.HasScanned)
        {
            _selectionLabel.Text = "";
            return;
        }
        var (bytes, items, groups) = panel.SelectionSummary();
        _selectionLabel.Text = panel.Module.ReportsSize
            ? $"Selected: {Format.Bytes(bytes)} in {groups} groups"
            : $"Selected: {items} items in {groups} groups";
    }

    private void RestartElevated()
    {
        SaveState();
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" });
            Close();
        }
        catch (Win32Exception)
        {
            // The user said no to the UAC prompt.
        }
    }

    private void SaveState()
    {
        try
        {
            _state.Save();
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Could not save settings: " + ex.Message;
        }
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        _cts?.Cancel();
        SaveState();
    }
}
