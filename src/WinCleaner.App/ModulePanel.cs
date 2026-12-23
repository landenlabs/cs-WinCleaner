using WinCleaner.Core;
using WinCleaner.Core.Modules.Shortcuts;
using WinCleaner.Core.State;
using WinCleaner.Core.Util;

namespace WinCleaner.App;

/// <summary>
/// Shows one module's cleanup groups with checkboxes, sorted into sections:
/// "Recent cleanups" (groups you clean often), "Recommended", "Optional", and empty or unavailable ones.
/// The lower list shows the items in the selected group; unchecking an item remembers it as excluded.
/// </summary>
public sealed class ModulePanel : UserControl
{
    private const int MaxEntriesShown = 5000;
    private const int ItemColumn = 0;
    private const int DetailsColumn = 4;

    private readonly AppState _state;
    private readonly ListView _groupList;
    private readonly ListView _entryList;
    private readonly Label _descriptionLabel;
    private readonly Label _headerLabel;
    private readonly CheckBox? _showAllBox;

    private readonly ListViewGroup _recentSection = new("recent", "Recent cleanups");
    private readonly ListViewGroup _recommendedSection = new("recommended", "Recommended");
    private readonly ListViewGroup _optionalSection = new("optional", "Optional - review before cleaning");
    private readonly ListViewGroup _adminSection = new("admin", "Requires administrator");
    private readonly ListViewGroup _allSection = new("all", "All items");
    private readonly ListViewGroup _emptySection = new("empty", "Nothing found");

    private IReadOnlyList<CleanupGroup> _groups = [];
    private bool _populating;
    private int? _entrySortColumn; // null = default order
    private bool _entrySortDescending;

    public ModulePanel(ICleanerModule module, AppState state)
    {
        Module = module;
        _state = state;
        Dock = DockStyle.Fill;

        _headerLabel = new Label
        {
            Dock = DockStyle.Fill,
            AutoSize = false,
            Padding = new Padding(4, 6, 4, 0),
            Text = module.Description,
            UseMnemonic = false,
        };

        _groupList = new ThemedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            HideSelection = false,
            MultiSelect = false,
            ShowGroups = true,
            ShowItemToolTips = true,
        };
        _groupList.Columns.Add("Cleanup group", 340);
        _groupList.Columns.Add("Category", 130);
        _groupList.Columns.Add("Items", 70, HorizontalAlignment.Right);
        _groupList.Columns.Add(module.ReportsSize ? "Size" : "", module.ReportsSize ? 90 : 0, HorizontalAlignment.Right);
        _groupList.Columns.Add("Last cleaned", 150);
        _groupList.Columns.Add("Status", 260);
        _groupList.Groups.AddRange([_recentSection, _recommendedSection, _optionalSection, _adminSection, _allSection, _emptySection]);
        foreach (ListViewGroup g in _groupList.Groups) g.CollapsedState = ListViewGroupCollapsedState.Expanded;
        _emptySection.CollapsedState = ListViewGroupCollapsedState.Collapsed;

        _groupList.ItemCheck += OnGroupItemCheck;
        _groupList.ItemChecked += OnGroupItemChecked;
        _groupList.SelectedIndexChanged += (_, _) => ShowEntries();

        _descriptionLabel = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 40,
            Padding = new Padding(4, 4, 4, 0),
            UseMnemonic = false,
            Text = "Select a group to see its items. Uncheck an item to keep it; the app remembers that choice.",
        };

        _entryList = new ThemedListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            HideSelection = false,
            ShowItemToolTips = true,
        };
        _entryList.Columns.Add("Item", 460);
        _entryList.Columns.Add(module.ReportsSize ? "Size" : "", module.ReportsSize ? 90 : 0, HorizontalAlignment.Right);
        _entryList.Columns.Add(module.ReportsSize ? "Files" : "", module.ReportsSize ? 70 : 0, HorizontalAlignment.Right);
        _entryList.Columns.Add("Cleaned before", 140);
        _entryList.Columns.Add("Details", 500);
        _entryList.ItemChecked += OnEntryItemChecked;
        _entryList.ColumnClick += OnEntryColumnClick;
        _entryList.ContextMenuStrip = BuildEntryMenu();

        var split = new SplitContainer
        {
            Dock = DockStyle.Fill,
            Orientation = Orientation.Horizontal,
            SplitterWidth = 6,
        };
        split.Panel1.Controls.Add(_groupList);
        split.Panel2.Controls.Add(_entryList);
        split.Panel2.Controls.Add(_descriptionLabel);

        Controls.Add(split);

        var header = new Panel { Dock = DockStyle.Top, Height = 28 };
        header.Controls.Add(_headerLabel);
        if (module.SupportsShowAll)
        {
            _showAllBox = new CheckBox
            {
                Text = "Show All", AutoSize = true, Dock = DockStyle.Right, Padding = new Padding(8, 0, 8, 0),
                Checked = state.ShowAllModules.Contains(module.Id),
            };
            new ToolTip().SetToolTip(_showAllBox, "Also list every item, not only the ones with a problem");
            _showAllBox.CheckedChanged += (_, _) =>
            {
                if (_showAllBox.Checked) state.ShowAllModules.Add(module.Id);
                else state.ShowAllModules.Remove(module.Id);
                ShowAllChanged?.Invoke(this, EventArgs.Empty);
            };
            header.Controls.Add(_showAllBox);
        }
        Controls.Add(header);

        // Give the group list most of the room once the control has a real size.
        Load += (_, _) =>
        {
            try { split.SplitterDistance = Math.Max(150, (int)(split.Height * 0.58)); }
            catch (InvalidOperationException) { /* window too small; keep the default */ }
        };
    }

    public ICleanerModule Module { get; }

    public bool HasScanned { get; private set; }

    /// <summary>Makes the next visit to this tab scan again, for example after its settings changed.</summary>
    public void InvalidateScan() => HasScanned = false;

    /// <summary>Raised when the checked groups or items change.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>Raised when "Show All" is checked or unchecked, so the form can scan again.</summary>
    public event EventHandler? ShowAllChanged;

    public bool ShowAll => _showAllBox?.Checked == true;

    /// <summary>"Show All" starts a scan, so it is off while the app is busy.</summary>
    public void SetBusy(bool busy)
    {
        if (_showAllBox is not null) _showAllBox.Enabled = !busy;
    }

    public void SetGroups(IReadOnlyList<CleanupGroup> groups)
    {
        HasScanned = true;
        _groups = groups;
        foreach (var e in groups.SelectMany(g => g.Entries))
            e.Included = !_state.IsExcluded(e.Key);
        PopulateGroups();
    }

    /// <summary>Groups that are checked, can be cleaned, and have at least one included item.</summary>
    public IReadOnlyList<CleanupGroup> CheckedGroups() =>
        _groupList.Items.Cast<ListViewItem>()
            .Where(i => i.Checked && i.Tag is CleanupGroup { Available: true } g && g.Entries.Any(e => e.Included))
            .Select(i => (CleanupGroup)i.Tag!)
            .ToList();

    public (long Bytes, int Items, int Groups) SelectionSummary()
    {
        var groups = CheckedGroups();
        return (groups.Sum(g => g.IncludedBytes),
            Module.ReportsSize ? groups.Sum(g => g.IncludedFiles) : groups.Sum(g => g.Entries.Count(e => e.Included)),
            groups.Count);
    }

    public void SetAllChecked(bool check)
    {
        foreach (ListViewItem item in _groupList.Items)
        {
            if (item.Tag is CleanupGroup { Available: true } g && g.Entries.Count > 0) item.Checked = check;
        }
    }

    private void PopulateGroups()
    {
        var selectedId = (_groupList.SelectedItems.Count > 0 ? _groupList.SelectedItems[0].Tag as CleanupGroup : null)?.Id;
        _populating = true;
        _groupList.BeginUpdate();
        try
        {
            _groupList.Items.Clear();
            var ordered = _groups
                .OrderByDescending(g => _state.FindHistory(g.Id)?.TimesCleaned ?? 0)
                .ThenByDescending(g => _state.FindHistory(g.Id)?.LastCleanedUtc ?? DateTime.MinValue)
                .ThenByDescending(g => Module.ReportsSize ? g.TotalBytes : g.Entries.Count)
                .ThenBy(g => g.Name);

            foreach (var g in ordered)
            {
                var history = _state.FindHistory(g.Id);
                var item = new ListViewItem(g.Name) { Tag = g, ToolTipText = g.Description, UseItemStyleForSubItems = true };
                item.SubItems.Add(g.Category);
                item.SubItems.Add(Module.ReportsSize && g.TotalFiles > 0 ? g.TotalFiles.ToString("N0") : g.Entries.Count.ToString("N0"));
                item.SubItems.Add(Module.ReportsSize ? Format.Bytes(g.IncludedBytes) : "");
                item.SubItems.Add(g.InfoOnly ? "" : history?.LastCleanedUtc is DateTime last
                    ? $"{last.ToLocalTime():g} ({history.TimesCleaned}x)"
                    : "Never");
                item.SubItems.Add(StatusText(g));

                item.Group = SectionFor(g);
                item.Checked = g.Available && g.Entries.Count > 0 && _state.ResolveChecked(g);
                if (!g.InfoOnly && (!g.Available || g.Entries.Count == 0)) item.ForeColor = SystemColors.GrayText;
                else if (g.Risk == RiskLevel.High) item.ForeColor = Theme.Danger;

                _groupList.Items.Add(item);
                if (g.Id == selectedId) item.Selected = true;
            }

            UpdateSectionHeaders();
        }
        finally
        {
            _groupList.EndUpdate();
            _populating = false;
        }

        if (_groupList.SelectedItems.Count == 0) ShowEntries();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private ListViewGroup SectionFor(CleanupGroup g)
    {
        if (g.InfoOnly) return _allSection;
        if (g.Entries.Count == 0) return _emptySection;
        if (!g.Available) return _adminSection;
        if (_state.IsRecent(g.Id)) return _recentSection;
        return _state.ResolveChecked(g) ? _recommendedSection : _optionalSection;
    }

    private void UpdateSectionHeaders()
    {
        foreach (ListViewGroup section in _groupList.Groups)
        {
            var baseName = section.Name switch
            {
                "recent" => "Recent cleanups",
                "recommended" => "Recommended",
                "optional" => "Optional - review before cleaning",
                "admin" => "Requires administrator (use Restart as administrator)",
                "all" => "All items (information only)",
                _ => "Nothing found",
            };
            section.Header = $"{baseName} ({section.Items.Count})";
        }
    }

    private static string StatusText(CleanupGroup g)
    {
        if (g.Notice is not null) return g.Notice;
        if (g.Entries.Count == 0) return "Clean";
        return g.Risk switch
        {
            RiskLevel.Safe => "Safe",
            RiskLevel.Low => "Low risk",
            RiskLevel.Medium => "Review first",
            _ => "High risk - review each item",
        };
    }

    private void OnGroupItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_populating) return;
        if (_groupList.Items[e.Index].Tag is CleanupGroup g && (!g.Available || g.Entries.Count == 0))
            e.NewValue = CheckState.Unchecked;
    }

    private void OnGroupItemChecked(object? sender, ItemCheckedEventArgs e)
    {
        if (_populating || e.Item.Tag is not CleanupGroup g || !g.Available || g.Entries.Count == 0) return;
        _state.History(g.Id).Checked = e.Item.Checked;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowEntries()
    {
        var g = _groupList.SelectedItems.Count > 0 ? _groupList.SelectedItems[0].Tag as CleanupGroup : null;
        var selected = _entryList.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag).ToHashSet();
        _populating = true;
        _entryList.BeginUpdate();
        try
        {
            _entryList.Items.Clear();
            _entryList.CheckBoxes = g is not { InfoOnly: true };
            if (g is null)
            {
                _descriptionLabel.Text = "Select a group to see its items. Uncheck an item to keep it; the app remembers that choice.";
                return;
            }

            _descriptionLabel.Text = g.Description + (g.Notice is null ? "" : $"  [{g.Notice}]");
            var history = _state.FindHistory(g.Id);

            // By default, items you have cleaned before come first, then the biggest.
            var ordered = g.Entries
                .OrderByDescending(e => history?.Entries.GetValueOrDefault(e.Key)?.TimesCleaned ?? 0)
                .ThenByDescending(e => e.Bytes)
                .ThenBy(e => g.InfoOnly ? "" : e.Display, StringComparer.OrdinalIgnoreCase); // full lists are already in order

            foreach (var e in SortEntries(ordered).Take(MaxEntriesShown))
            {
                var eh = history?.Entries.GetValueOrDefault(e.Key);
                var item = new ListViewItem(e.Display) { Tag = e, Checked = e.Included, ToolTipText = e.Detail ?? e.Display };
                item.SubItems.Add(Module.ReportsSize ? Format.Bytes(e.Bytes) : "");
                item.SubItems.Add(Module.ReportsSize ? e.FileCount.ToString("N0") : "");
                item.SubItems.Add(eh is null ? "" : $"{eh.TimesCleaned}x, last {eh.LastCleanedUtc.ToLocalTime():d}");
                item.SubItems.Add(e.Detail ?? "");
                _entryList.Items.Add(item);
                if (selected.Contains(e)) item.Selected = true;
            }

            if (g.Entries.Count > MaxEntriesShown)
                _descriptionLabel.Text += $"  (showing the first {MaxEntriesShown:N0} of {g.Entries.Count:N0} items)";
        }
        finally
        {
            _entryList.EndUpdate();
            _populating = false;
        }
    }

    /// <summary>Applies the clicked column's sort; ties keep the default order and blanks stay at the bottom.</summary>
    private IEnumerable<CleanupEntry> SortEntries(IEnumerable<CleanupEntry> entries)
    {
        if (_entrySortColumn is not int column) return entries;
        Func<CleanupEntry, string> key = column == ItemColumn ? e => e.Display : e => e.Detail ?? "";
        var sorted = entries.OrderBy(e => key(e).Length == 0);
        return _entrySortDescending
            ? sorted.ThenByDescending(key, StringComparer.CurrentCultureIgnoreCase)
            : sorted.ThenBy(key, StringComparer.CurrentCultureIgnoreCase);
    }

    /// <summary>Clicking "Item" or "Details" cycles through ascending, descending and the default order.</summary>
    private void OnEntryColumnClick(object? sender, ColumnClickEventArgs e)
    {
        if (e.Column is not (ItemColumn or DetailsColumn)) return;

        if (_entrySortColumn != e.Column) (_entrySortColumn, _entrySortDescending) = (e.Column, false);
        else if (!_entrySortDescending) _entrySortDescending = true;
        else (_entrySortColumn, _entrySortDescending) = (null, false);

        var arrow = _entrySortDescending ? " \u25BC" : " \u25B2";
        _entryList.Columns[ItemColumn].Text = "Item" + (_entrySortColumn == ItemColumn ? arrow : "");
        _entryList.Columns[DetailsColumn].Text = "Details" + (_entrySortColumn == DetailsColumn ? arrow : "");
        ShowEntries();
    }

    private void OnEntryItemChecked(object? sender, ItemCheckedEventArgs e)
    {
        if (_populating || e.Item.Tag is not CleanupEntry entry) return;
        entry.Included = e.Item.Checked;
        _state.SetExcluded(entry.Key, !e.Item.Checked);

        if (_groupList.SelectedItems.Count > 0 && _groupList.SelectedItems[0].Tag is CleanupGroup g && Module.ReportsSize)
            _groupList.SelectedItems[0].SubItems[3].Text = Format.Bytes(g.IncludedBytes);
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private ContextMenuStrip BuildEntryMenu()
    {
        var menu = new ContextMenuStrip();
        bool shortcuts = Module is ShortcutsModule;
        var open = new ToolStripMenuItem(shortcuts ? "Open shortcut's folder" : "Show in Explorer", null, (_, _) =>
        {
            if (SelectedEntryPath() is { } path) ExplorerWindow.Show(this, path);
        });
        var openTarget = new ToolStripMenuItem("Open target's folder", null, (_, _) =>
        {
            if (SelectedTargetPath() is { } path) ExplorerWindow.Show(this, path);
        }) { Visible = shortcuts, ToolTipText = "If the target is gone, opens the nearest folder that still exists" };
        var copy = new ToolStripMenuItem("Copy", null, (_, _) =>
        {
            if (_entryList.SelectedItems.Count > 0 && _entryList.SelectedItems[0].Tag is CleanupEntry e)
                Clipboard.SetText(e.Detail is null ? e.Display : $"{e.Display}\t{e.Detail}");
        });
        var keepAll = new ToolStripMenuItem("Uncheck all items in this group", null, (_, _) => SetAllEntries(false));
        var includeAll = new ToolStripMenuItem("Check all items in this group", null, (_, _) => SetAllEntries(true));
        menu.Items.AddRange([open, openTarget, copy, new ToolStripSeparator(), includeAll, keepAll]);
        menu.Opening += (_, _) =>
        {
            open.Enabled = SelectedEntryPath() is not null;
            openTarget.Enabled = SelectedTargetPath() is not null;
        };
        return menu;
    }

    private void SetAllEntries(bool check)
    {
        if (!_entryList.CheckBoxes) return; // a Show All list
        foreach (ListViewItem item in _entryList.Items) item.Checked = check;
    }

    private string? SelectedTargetPath() =>
        _entryList.SelectedItems.Count > 0 && _entryList.SelectedItems[0].Tag is CleanupEntry { TargetPath: { } target }
            ? Environment.ExpandEnvironmentVariables(target)
            : null;

    private string? SelectedEntryPath()
    {
        if (_entryList.SelectedItems.Count == 0 || _entryList.SelectedItems[0].Tag is not CleanupEntry e) return null;
        foreach (var candidate in new[] { e.Tag as string, e.Key, e.Key.Split('|').LastOrDefault() })
        {
            if (string.IsNullOrEmpty(candidate)) continue;
            try
            {
                if (Path.IsPathFullyQualified(candidate) && (File.Exists(candidate) || Directory.Exists(candidate))) return candidate;
            }
            catch
            {
                // not a path
            }
        }
        return null;
    }
}
