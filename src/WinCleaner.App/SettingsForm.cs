using WinCleaner.Core.State;
using WinCleaner.Core.Util;

namespace WinCleaner.App;

/// <summary>Settings dialog: extra folders to check for broken shortcuts.</summary>
public sealed class SettingsForm : Form
{
    private readonly AppState _state;
    private readonly ListBox _folders;
    private readonly TextBox _pathBox;
    private readonly CheckBox _subfolders;

    public SettingsForm(AppState state)
    {
        _state = state;
        Text = "Settings";
        Font = new Font("Segoe UI", 9F);
        Icon = AppIcon.Value;
        ClientSize = new Size(620, 380);
        MinimumSize = new Size(480, 320);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 5, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var label = new Label
        {
            Text = "Folders to check for broken shortcuts. The desktop is always checked.",
            AutoSize = true, Margin = new Padding(3, 0, 3, 6),
        };
        layout.Controls.Add(label, 0, 0);
        layout.SetColumnSpan(label, 3);

        _pathBox = new TextBox
        {
            Dock = DockStyle.Fill, PlaceholderText = @"Type or paste a folder, e.g. %AppData%\Microsoft\Windows\Start Menu",
            AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.FileSystemDirectories,
            AccessibleName = "Folder to add",
        };
        var add = new Button { Text = "&Add", AutoSize = true };
        add.Click += (_, _) => AddTyped();
        var browse = new Button { Text = "&Browse...", AutoSize = true };
        browse.Click += (_, _) => Browse();
        layout.Controls.Add(_pathBox, 0, 1);
        layout.Controls.Add(add, 1, 1);
        layout.Controls.Add(browse, 2, 1);

        _folders = new ListBox
        {
            Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
            SelectionMode = SelectionMode.MultiExtended, AccessibleName = "Folders to check",
        };
        _folders.Items.AddRange([.. state.ShortcutFolders]);
        var remove = new Button { Text = "&Remove", AutoSize = true, Enabled = false };
        remove.Click += (_, _) => RemoveSelected();
        _folders.SelectedIndexChanged += (_, _) => remove.Enabled = _folders.SelectedIndex >= 0;
        _folders.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) RemoveSelected();
        };
        layout.Controls.Add(_folders, 0, 2);
        layout.SetColumnSpan(_folders, 2);
        layout.Controls.Add(remove, 2, 2);

        _subfolders = new CheckBox { Text = "Also check &subfolders (including those on the desktop)", AutoSize = true, Checked = state.ShortcutSubfolders };
        layout.Controls.Add(_subfolders, 0, 3);
        layout.SetColumnSpan(_subfolders, 3);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 8, 0, 0) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var ok = new Button { Text = "OK", AutoSize = true };
        ok.Click += (_, _) => Accept();
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons, 0, 4);
        layout.SetColumnSpan(buttons, 3);

        Controls.Add(layout);
        // Enter adds the folder while one is being typed, and otherwise closes the dialog.
        AcceptButton = ok;
        _pathBox.TextChanged += (_, _) => AcceptButton = _pathBox.Text.Trim().Length > 0 ? add : ok;
        CancelButton = cancel;
    }

    private bool AddTyped()
    {
        var text = _pathBox.Text.Trim().Trim('"').Trim();
        if (text.Length == 0) return true;
        var expanded = Environment.ExpandEnvironmentVariables(text);
        if (!Path.IsPathFullyQualified(expanded) || !Directory.Exists(expanded))
        {
            MessageBox.Show(this, $"Folder not found:\n\n{expanded}\n\nEnter the full path of an existing folder.", "Settings",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _pathBox.Focus();
            return false;
        }
        AddFolder(text);
        _pathBox.Clear();
        return true;
    }

    private void AddFolder(string folder)
    {
        var key = PathCheck.Normalize(folder);
        if (!_folders.Items.Cast<string>().Any(f => PathCheck.Normalize(f) == key)) _folders.Items.Add(folder);
    }

    private void Browse()
    {
        using var dlg = new FolderBrowserDialog { Description = "Folder to check for broken shortcuts", UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) AddFolder(dlg.SelectedPath);
    }

    private void RemoveSelected()
    {
        foreach (var item in _folders.SelectedItems.Cast<object>().ToList()) _folders.Items.Remove(item);
    }

    private void Accept()
    {
        if (!AddTyped()) return; // a typed folder that wasn't added yet still counts
        _state.ShortcutFolders = [.. _folders.Items.Cast<string>()];
        _state.ShortcutSubfolders = _subfolders.Checked;
        DialogResult = DialogResult.OK;
    }
}
