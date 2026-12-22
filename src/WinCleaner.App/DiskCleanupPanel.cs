using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using WinCleaner.Core.Modules.DiskCleanup;
using WinCleaner.Core.Util;

namespace WinCleaner.App;

/// <summary>
/// Read-only status tab: shows what Windows Disk Cleanup (cleanmgr.exe) would offer to remove,
/// using the same handlers and sizes. When elevated this matches "Clean up system files".
/// </summary>
public sealed class DiskCleanupPanel : UserControl
{
    private readonly bool _elevated;
    private readonly Label _headerLabel;
    private readonly Label _summaryLabel;
    private readonly ComboBox _driveCombo;
    private readonly ListView _list;
    private readonly ListViewGroup _shownSection = new("shown", "Listed by Disk Cleanup");
    private readonly ListViewGroup _hiddenSection = new("hidden", "Not listed (empty, not applicable or failed)");
    private IReadOnlyList<DiskCleanupItem> _items = [];

    public DiskCleanupPanel(bool elevated)
    {
        _elevated = elevated;
        Dock = DockStyle.Fill;

        _headerLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 28,
            Padding = new Padding(4, 6, 4, 0),
            UseMnemonic = false,
            Text = elevated
                ? "What Windows Disk Cleanup \"Clean up system files\" would remove. Status only: nothing is deleted here."
                : "What Windows Disk Cleanup would remove. Restart as administrator to see the \"Clean up system files\" list. Status only: nothing is deleted here.",
        };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(2, 2, 2, 0), WrapContents = false };
        bar.Controls.Add(new Label { Text = "Drive:", AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        _driveCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 70 };
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            _driveCombo.Items.Add(d.Name.TrimEnd('\\'));
        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        _driveCombo.SelectedItem = _driveCombo.Items.Contains(systemDrive) ? systemDrive : null;
        if (_driveCombo.SelectedIndex < 0 && _driveCombo.Items.Count > 0) _driveCombo.SelectedIndex = 0;
        _driveCombo.SelectedIndexChanged += (_, _) => DriveChanged?.Invoke(this, EventArgs.Empty);
        bar.Controls.Add(_driveCombo);

        var open = new Button { Text = "Open Disk Cleanup", AutoSize = true, Margin = new Padding(12, 3, 3, 3) };
        open.Click += (_, _) => OpenCleanMgr();
        var copy = new Button { Text = "Copy summary", AutoSize = true };
        copy.Click += (_, _) =>
        {
            if (_items.Count > 0) Clipboard.SetText(SummaryText());
        };
        bar.Controls.Add(open);
        bar.Controls.Add(copy);

        _summaryLabel = new Label { AutoSize = true, Margin = new Padding(16, 8, 3, 0), UseMnemonic = false, Font = new Font(Font, FontStyle.Bold) };
        bar.Controls.Add(_summaryLabel);

        _list = new ThemedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            ShowGroups = true,
            ShowItemToolTips = true,
        };
        _list.Columns.Add("Files to delete", 300);
        _list.Columns.Add("Size", 90, HorizontalAlignment.Right);
        _list.Columns.Add("Checked by default", 120);
        _list.Columns.Add("Handler (VolumeCaches key)", 220);
        _list.Columns.Add("Time", 60, HorizontalAlignment.Right);
        _list.Columns.Add("Description / status", 600);
        _list.Groups.AddRange([_shownSection, _hiddenSection]);
        _hiddenSection.CollapsedState = ListViewGroupCollapsedState.Collapsed;
        _shownSection.CollapsedState = ListViewGroupCollapsedState.Expanded;

        Controls.Add(_list);
        Controls.Add(bar);
        Controls.Add(_headerLabel);
    }

    public bool HasScanned { get; private set; }

    public string Drive => _driveCombo.SelectedItem as string ?? "C:";

    /// <summary>Raised when the user picks another drive, so the form can rescan.</summary>
    public event EventHandler? DriveChanged;

    public long ShownBytes => _items.Where(i => i.ShownByDiskCleanup).Sum(i => i.Bytes);

    public void SetItems(IReadOnlyList<DiskCleanupItem> items)
    {
        HasScanned = true;
        _items = items;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var i in items.OrderByDescending(i => i.ShownByDiskCleanup).ThenByDescending(i => i.Bytes).ThenBy(i => i.DisplayName))
            {
                var row = new ListViewItem(i.DisplayName) { ToolTipText = i.Description, Group = i.ShownByDiskCleanup ? _shownSection : _hiddenSection };
                row.SubItems.Add(Format.Bytes(i.Bytes));
                row.SubItems.Add(i.EnabledByDefault ? "Yes" : "");
                row.SubItems.Add(i.KeyName);
                row.SubItems.Add($"{i.Elapsed.TotalSeconds:0.0} s");
                row.SubItems.Add(i.Note is null ? i.Description : $"[{i.Note}] {i.Description}");
                if (!i.ShownByDiskCleanup) row.ForeColor = SystemColors.GrayText;
                _list.Items.Add(row);
            }
            _shownSection.Header = $"Listed by Disk Cleanup ({_shownSection.Items.Count})";
            _hiddenSection.Header = $"Not listed - empty, not applicable or failed ({_hiddenSection.Items.Count})";
        }
        finally
        {
            _list.EndUpdate();
        }

        var byDefault = items.Where(i => i.ShownByDiskCleanup && i.EnabledByDefault).Sum(i => i.Bytes);
        _summaryLabel.Text = $"Total: {Format.Bytes(ShownBytes)}    Checked by default: {Format.Bytes(byDefault)}";
    }

    private string SummaryText()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Disk Cleanup{(_elevated ? " (system files)" : "")} for {Drive} - {DateTime.Now:g}");
        foreach (var i in _items.Where(i => i.ShownByDiskCleanup).OrderByDescending(i => i.Bytes))
            sb.AppendLine($"{Format.Bytes(i.Bytes),12}  {(i.EnabledByDefault ? "[x]" : "[ ]")} {i.DisplayName}");
        sb.AppendLine($"{Format.Bytes(ShownBytes),12}  Total");
        return sb.ToString();
    }

    private void OpenCleanMgr()
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cleanmgr.exe");
        try
        {
            // Started elevated, cleanmgr goes straight to the "Clean up system files" list.
            Process.Start(new ProcessStartInfo(exe, $"/d {Drive.TrimEnd(':')}") { UseShellExecute = true, Verb = "runas" });
        }
        catch (Win32Exception)
        {
            // The user said no to the UAC prompt.
        }
    }
}
