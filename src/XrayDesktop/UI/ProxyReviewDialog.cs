using System.Diagnostics;
using XrayDesktop.Windows;

namespace XrayDesktop.UI;

internal enum ProxyDecision { None, RestoreOriginal, KeepCurrent, ForgetRecord }

// Shows what Windows has now and what the app recorded, and asks which one wins.
internal static class ProxyReviewDialog
{
    internal static ProxyDecision Ask(IWin32Window owner, ProxyStatus reviewed)
    {
        var decision = ProxyDecision.None;
        using var dialog = new Form { Text = "Windows proxy settings (private)", AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi, StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false, Size = new Size(720, 500), MinimumSize = new Size(520, 380) };
        var text = new TextBox
        {
            Multiline = true, ReadOnly = true, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Both, WordWrap = false,
            Text = string.Join("\r\n\r\n", reviewed.Detail, "NOW IN WINDOWS\r\n" + Describe(reviewed.Current), "BEFORE THIS APP\r\n" + Describe(reviewed.Journal?.Original),
                "SET BY THIS APP\r\n" + Describe(reviewed.Journal?.Applied), "These values can contain private addresses or passwords; do not share them.\r\nYou can always set your proxy by hand in Windows Settings > Network & internet > Proxy.")
        };
        var bar = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Bottom, WrapContents = true };
        var unreadable = reviewed.State == ProxyState.UnreadableRecord;
        AddChoice("Restore the original", ProxyDecision.RestoreOriginal, reviewed.Current is not null && reviewed.Journal is not null,
            "Restore the saved original settings, even if another program changed them since?");
        AddChoice("Keep what Windows has now", ProxyDecision.KeepCurrent, reviewed.State == ProxyState.Conflict,
            "Keep what Windows has now and forget the saved original? Windows settings are not changed. If they still point at this app, you may lose internet access.");
        if (unreadable) AddChoice("Forget the unreadable record", ProxyDecision.ForgetRecord, true,
            "First check in Windows Settings that your proxy is how you want it. Forgetting the record changes nothing in Windows; the app then treats the current settings as yours.\n\nForget the record?");
        var settings = new Button { Text = "Open Windows proxy settings", AutoSize = true };
        settings.Click += (_, _) => { using var opened = Process.Start(new ProcessStartInfo("ms-settings:network-proxy") { UseShellExecute = true }); };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        bar.Controls.AddRange([settings, close]);
        dialog.Controls.Add(text); dialog.Controls.Add(bar); dialog.CancelButton = close;
        dialog.ShowDialog(owner);
        return decision;

        void AddChoice(string label, ProxyDecision value, bool enabled, string question)
        {
            var button = new Button { Text = label, AutoSize = true, Enabled = enabled };
            button.Click += (_, _) =>
            {
                if (MessageBox.Show(dialog, question, "Please confirm", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                decision = value; dialog.Close();
            };
            bar.Controls.Add(button);
        }
    }

    private static string Describe(ProxySettings? value)
    {
        if (value is null) return "Not available";
        var modes = new List<string>();
        if ((value.Flags & ProxySettings.Manual) != 0) modes.Add("manual proxy");
        if ((value.Flags & ProxySettings.AutoUrl) != 0) modes.Add("setup script");
        if ((value.Flags & ProxySettings.AutoDetect) != 0) modes.Add("detect automatically");
        return $"Mode: {(modes.Count == 0 ? "no proxy" : string.Join(", ", modes))}\r\nServer: {value.Server}\r\nNot used for: {value.Bypass}\r\nScript: {value.Pac}";
    }
}
