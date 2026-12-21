using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinCleaner.App;

/// <summary>Shows an error report with a button that copies it to the clipboard.</summary>
public sealed class CrashDialog : Form
{
    public CrashDialog(string title, string summary, string report, string? savedPath, bool offerExit)
    {
        Text = title;
        Font = new Font("Segoe UI", 9F);
        Icon = AppIcon.Value;
        ClientSize = new Size(860, 480);
        MinimumSize = new Size(520, 300);
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = false;
        KeyPreview = true;

        var label = new Label
        {
            Dock = DockStyle.Top, AutoSize = false, Height = 62, Padding = new Padding(10, 10, 10, 4), UseMnemonic = false, AutoEllipsis = true,
            Text = summary + (savedPath is null ? "" : $"\nSaved to {savedPath}"),
        };
        var box = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false,
            BackColor = SystemColors.Window, Font = new Font("Consolas", 9F), Text = report.ReplaceLineEndings("\r\n"),
            AccessibleName = "Error report",
        };

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(6) };
        var close = new Button { Text = offerExit ? "Continue" : "Close", AutoSize = true, DialogResult = DialogResult.OK };
        var copy = new Button { Text = "&Copy to clipboard", AutoSize = true };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(box.Text);
                copy.Text = "Copied";
            }
            catch (ExternalException)
            {
                copy.Text = "Clipboard busy - try again";
            }
        };
        buttons.Controls.Add(close);
        if (offerExit) buttons.Controls.Add(new Button { Text = "E&xit WinCleaner", AutoSize = true, DialogResult = DialogResult.Abort });
        buttons.Controls.Add(copy);
        if (savedPath is not null)
        {
            var open = new Button { Text = "&Open folder", AutoSize = true };
            open.Click += (_, _) => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{savedPath}\"") { UseShellExecute = true });
            buttons.Controls.Add(open);
        }

        Controls.Add(box);
        Controls.Add(label);
        Controls.Add(buttons);
        AcceptButton = copy;
        CancelButton = close;
        ActiveControl = copy;
    }
}
