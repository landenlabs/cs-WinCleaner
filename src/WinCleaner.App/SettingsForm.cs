using WinCleaner.Core.State;

namespace WinCleaner.App;

/// <summary>Settings dialog: extra folders to check for broken shortcuts, and project folders to check for build output.</summary>
public sealed class SettingsForm : Form
{
    private readonly AppState _state;
    private readonly FolderListEditor _shortcuts;
    private readonly FolderListEditor _projects;
    private readonly CheckBox _subfolders;

    public SettingsForm(AppState state)
    {
        _state = state;
        Text = "Settings";
        Font = new Font("Segoe UI", 9F);
        Icon = AppIcon.Value;
        ClientSize = new Size(620, 520);
        MinimumSize = new Size(480, 460);
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(12) };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _shortcuts = new FolderListEditor("Folders to check for broken shortcuts. The desktop is always checked.",
            @"%AppData%\Microsoft\Windows\Start Menu", state.ShortcutFolders);
        _subfolders = new CheckBox
        {
            Text = "Also check &subfolders (including those on the desktop)", AutoSize = true, Checked = state.ShortcutSubfolders,
            Margin = new Padding(3, 0, 3, 16),
        };
        _projects = new FolderListEditor("Project folders to check for build output. Subfolders are always checked.",
            @"%UserProfile%\source\repos", state.ProjectFolders);
        layout.Controls.Add(_shortcuts, 0, 0);
        layout.Controls.Add(_subfolders, 0, 1);
        layout.Controls.Add(_projects, 0, 2);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 8, 0, 0) };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var ok = new Button { Text = "OK", AutoSize = true };
        ok.Click += (_, _) => Accept();
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        layout.Controls.Add(buttons, 0, 3);

        Controls.Add(layout);
        // Enter adds the folder while one is being typed, and otherwise closes the dialog.
        AcceptButton = ok;
        foreach (var editor in new[] { _shortcuts, _projects })
            editor.TypingChanged += (_, _) => AcceptButton = editor.HasTypedText ? editor.AddButton : ok;
        CancelButton = cancel;
    }

    private void Accept()
    {
        if (!_shortcuts.AddTyped() || !_projects.AddTyped()) return; // a typed folder that wasn't added yet still counts
        _state.ShortcutFolders = _shortcuts.Folders;
        _state.ShortcutSubfolders = _subfolders.Checked;
        _state.ProjectFolders = _projects.Folders;
        DialogResult = DialogResult.OK;
    }
}
