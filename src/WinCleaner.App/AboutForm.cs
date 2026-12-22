using System.Diagnostics;
using System.Reflection;

namespace WinCleaner.App;

/// <summary>About dialog: version, copyright, license, and links to the website, GitHub and privacy policy.</summary>
public sealed class AboutForm : Form
{
    public const string HomeUrl = "https://landenlabs.com";
    public const string GitHubUrl = "https://github.com/landenlabs/cs-WinCleaner";
    public const string PrivacyUrl = "https://landenlabs.github.io/cs-WinCleaner/privacy.html";
    public const string LicenseUrl = GitHubUrl + "/blob/main/LICENSE";

    public AboutForm()
    {
        var asm = Assembly.GetExecutingAssembly();
        var version = asm.GetName().Version?.ToString(3) ?? "";
        var copyright = asm.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "Copyright © LanDen Labs";

        Text = "About WinCleaner";
        Icon = AppIcon.Value;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Font = new Font("Segoe UI", 9F);
        Padding = new Padding(16);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 2,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Fill,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var icon = new PictureBox
        {
            Image = new Icon(AppIcon.Value, 128, 128).ToBitmap(),
            SizeMode = PictureBoxSizeMode.Zoom,
            Size = new Size(96, 96),
            Margin = new Padding(0, 0, 16, 0),
        };
        layout.Controls.Add(icon, 0, 0);
        layout.SetRowSpan(icon, 9);

        void AddLabel(string text, Font? font = null, int topMargin = 2) =>
            layout.Controls.Add(new Label
            {
                Text = text, AutoSize = true, UseMnemonic = false, Font = font ?? Font,
                Margin = new Padding(0, topMargin, 0, 2),
            }, 1, layout.RowCount++);

        void AddLink(string caption, string url)
        {
            var link = new LinkLabel { Text = caption, AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 2, 0, 2) };
            if (Theme.IsDark) link.LinkColor = Color.LightSkyBlue; // the default is dark blue
            link.LinkClicked += (_, _) => OpenUrl(url);
            new ToolTip().SetToolTip(link, url);
            layout.Controls.Add(link, 1, layout.RowCount++);
        }

        AddLabel($"WinCleaner v{version}", new Font(Font.FontFamily, 13F, FontStyle.Bold), 0);
        AddLabel("Windows cleanup for temp files, environment variables, Store app leftovers, startup entries and broken shortcuts.");
        AddLabel(copyright, topMargin: 10);
        AddLabel("Open source under the Apache License 2.0.");
        AddLink("Website: landenlabs.com", HomeUrl);
        AddLink("Source code on GitHub", GitHubUrl);
        AddLink("Privacy policy", PrivacyUrl);
        AddLink("License", LicenseUrl);

        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right, Margin = new Padding(0, 16, 0, 0) };
        layout.Controls.Add(ok, 1, layout.RowCount++);

        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = ok;
    }

    private void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Could not open {url}\n\n{ex.Message}", "WinCleaner", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
