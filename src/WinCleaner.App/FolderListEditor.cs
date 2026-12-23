using WinCleaner.Core.Util;

namespace WinCleaner.App;

/// <summary>A list of folders with a box to type one, and Add, Browse and Remove buttons.</summary>
internal sealed class FolderListEditor : TableLayoutPanel
{
    private readonly string _title;
    private readonly ListBox _folders;
    private readonly TextBox _pathBox;

    public FolderListEditor(string title, string example, IEnumerable<string> folders)
    {
        _title = title;
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 0, 0, 8);
        ColumnCount = 3;
        RowCount = 3;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var label = new Label { Text = title, AutoSize = true, Margin = new Padding(3, 0, 3, 6) };
        Controls.Add(label, 0, 0);
        SetColumnSpan(label, 3);

        _pathBox = new TextBox
        {
            Dock = DockStyle.Fill, PlaceholderText = $"Type or paste a folder, e.g. {example}",
            AutoCompleteMode = AutoCompleteMode.SuggestAppend, AutoCompleteSource = AutoCompleteSource.FileSystemDirectories,
            AccessibleName = "Folder to add. " + title,
        };
        AddButton = new Button { Text = "Add", AutoSize = true };
        AddButton.Click += (_, _) => AddTyped();
        var browse = new Button { Text = "Browse...", AutoSize = true };
        browse.Click += (_, _) => Browse();
        Controls.Add(_pathBox, 0, 1);
        Controls.Add(AddButton, 1, 1);
        Controls.Add(browse, 2, 1);

        _folders = new ListBox
        {
            Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true,
            SelectionMode = SelectionMode.MultiExtended, AccessibleName = title,
        };
        _folders.Items.AddRange([.. folders]);
        var remove = new Button { Text = "Remove", AutoSize = true, Enabled = false };
        remove.Click += (_, _) => RemoveSelected();
        _folders.SelectedIndexChanged += (_, _) => remove.Enabled = _folders.SelectedIndex >= 0;
        _folders.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) RemoveSelected();
        };
        Controls.Add(_folders, 0, 2);
        SetColumnSpan(_folders, 2);
        Controls.Add(remove, 2, 2);

        _pathBox.TextChanged += (_, _) => TypingChanged?.Invoke(this, EventArgs.Empty);
        _pathBox.Enter += (_, _) => TypingChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised when text is typed or the box gets the focus, so the dialog can choose what Enter does.</summary>
    public event EventHandler? TypingChanged;

    public Button AddButton { get; }

    public bool HasTypedText => _pathBox.Text.Trim().Length > 0;

    public List<string> Folders => [.. _folders.Items.Cast<string>()];

    /// <summary>Adds the typed folder, if any. Returns false when it doesn't exist.</summary>
    public bool AddTyped()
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
        using var dlg = new FolderBrowserDialog { Description = _title, UseDescriptionForTitle = true };
        if (dlg.ShowDialog(this) == DialogResult.OK) AddFolder(dlg.SelectedPath);
    }

    private void RemoveSelected()
    {
        foreach (var item in _folders.SelectedItems.Cast<object>().ToList()) _folders.Items.Remove(item);
    }
}
