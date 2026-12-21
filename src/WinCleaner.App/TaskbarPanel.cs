using System.Diagnostics;
using WinCleaner.Core.Modules.Taskbar;

namespace WinCleaner.App;

/// <summary>Read-only tab that lists everything on the taskbar. Click a column header to sort.</summary>
public sealed class TaskbarPanel : UserControl
{
    private static readonly (string Text, int Width)[] Columns =
        [("#", 50), ("Name", 300), ("Type", 130), ("Date", 150), ("Date is", 160), ("Path", 460), ("Details", 460)];

    private readonly ListView _list;
    private readonly ComboBox _typeCombo;
    private IReadOnlyList<TaskbarItem> _items = [];
    private int _sortColumn;
    private bool _descending;

    public TaskbarPanel()
    {
        Dock = DockStyle.Fill;

        var header = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 28,
            Padding = new Padding(4, 6, 4, 0),
            UseMnemonic = false,
            Text = "Pinned items, open windows and tray icons on the taskbar. Click a column header to sort. List only: nothing is changed here.",
        };

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 34, Padding = new Padding(2, 2, 2, 0), WrapContents = false };
        bar.Controls.Add(new Label { Text = "Show:", AutoSize = true, Margin = new Padding(3, 8, 3, 0) });
        _typeCombo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        _typeCombo.Items.AddRange(["All types", TaskbarScanner.PinnedShortcut, TaskbarScanner.PinnedApp, TaskbarScanner.OpenWindow, TaskbarScanner.TrayIcon]);
        _typeCombo.SelectedIndex = 0;
        _typeCombo.SelectedIndexChanged += (_, _) => Populate();
        bar.Controls.Add(_typeCombo);

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            ShowItemToolTips = true,
        };
        foreach (var (text, width) in Columns) _list.Columns.Add(text, width);
        _list.ColumnClick += (_, e) =>
        {
            _descending = e.Column == _sortColumn && !_descending;
            _sortColumn = e.Column;
            Populate();
        };
        _list.ContextMenuStrip = BuildMenu();

        Controls.Add(_list);
        Controls.Add(bar);
        Controls.Add(header);
    }

    public bool HasScanned { get; private set; }

    public void SetItems(IReadOnlyList<TaskbarItem> items)
    {
        HasScanned = true;
        _items = items;
        Populate();
    }

    private void Populate()
    {
        for (int i = 0; i < Columns.Length; i++)
            _list.Columns[i].Text = Columns[i].Text + (i != _sortColumn ? "" : _descending ? " ▼" : " ▲");

        var shown = _typeCombo.SelectedIndex <= 0 ? _items : _items.Where(i => i.Type == (string)_typeCombo.SelectedItem!);
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var i in Sort(shown))
            {
                var row = new ListViewItem(i.Position.ToString()) { Tag = i, ToolTipText = i.Details };
                row.SubItems.AddRange([i.Name, i.Type, i.Date?.ToString("g") ?? "", i.Date is null ? "" : i.DateMeaning, i.Path, i.Details]);
                if (i.Broken) row.ForeColor = Color.DarkRed;
                _list.Items.Add(row);
            }
        }
        finally
        {
            _list.EndUpdate();
        }
    }

    private IEnumerable<TaskbarItem> Sort(IEnumerable<TaskbarItem> items)
    {
        if (_sortColumn == 0) return _descending ? items.OrderByDescending(i => i.Position) : items.OrderBy(i => i.Position);
        if (_sortColumn == 3)
        {
            // Items without a date stay at the bottom either way.
            var dated = items.OrderBy(i => i.Date is null);
            return (_descending ? dated.ThenByDescending(i => i.Date) : dated.ThenBy(i => i.Date)).ThenBy(i => i.Position);
        }

        Func<TaskbarItem, string> key = _sortColumn switch
        {
            1 => i => i.Name,
            2 => i => i.Type,
            4 => i => i.DateMeaning,
            5 => i => i.Path,
            _ => i => i.Details,
        };
        var sorted = items.OrderBy(i => key(i).Length == 0);
        return (_descending
            ? sorted.ThenByDescending(key, StringComparer.CurrentCultureIgnoreCase)
            : sorted.ThenBy(key, StringComparer.CurrentCultureIgnoreCase)).ThenBy(i => i.Position);
    }

    private TaskbarItem? Selected => _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as TaskbarItem : null;

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        var open = new ToolStripMenuItem("Show in Explorer", null, (_, _) =>
        {
            if (Selected is { } i)
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{i.Path}\"") { UseShellExecute = true });
        });
        var copy = new ToolStripMenuItem("Copy", null, (_, _) =>
        {
            var rows = _list.SelectedItems.Cast<ListViewItem>().Select(r => (TaskbarItem)r.Tag!)
                .Select(i => string.Join('\t', i.Name, i.Type, i.Date?.ToString("g"), i.Path));
            Clipboard.SetText(string.Join(Environment.NewLine, rows));
        });
        menu.Items.AddRange([open, copy]);
        menu.Opening += (_, _) =>
        {
            copy.Enabled = Selected is not null;
            open.Enabled = Selected is { Path.Length: > 0 } i && (File.Exists(i.Path) || Directory.Exists(i.Path));
        };
        return menu;
    }
}
