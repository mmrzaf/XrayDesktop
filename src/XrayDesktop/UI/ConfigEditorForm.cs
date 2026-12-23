using System.Text.Json;
using System.Text.Json.Nodes;
using XrayDesktop.Config;

namespace XrayDesktop.UI;

internal sealed class ConfigEditorForm : Form
{
    private readonly TextBox editor = new() { Multiline = true, AcceptsTab = true, AcceptsReturn = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 10), MaxLength = ProfileStore.MaxConfigBytes };
    private readonly EditableConfig config;
    private readonly string shown;
    private readonly Func<byte[], Task<string?>> validate;
    private readonly FlowLayoutPanel bar = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8), WrapContents = true };
    private bool busy;
    internal byte[]? SavedBytes { get; private set; }

    // validate returns null for a valid configuration, otherwise what is wrong.
    internal ConfigEditorForm(byte[] bytes, Func<byte[], Task<string?>> validate)
    {
        config = new EditableConfig(bytes);
        this.validate = validate;
        Text = "Edit configuration"; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(500, 340); Size = new Size(850, 650);
        editor.Text = config.Text;
        shown = editor.Text;
        var hint = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8, 6, 8, 4), ForeColor = SystemColors.GrayText,
            Text = "Xray checks the configuration when you save. It is stored as plain text next to the app, so keep the folder private." };
        var save = Add("Save", () => RunAsync(SaveAsync));
        save.Font = new Font(save.Font, FontStyle.Bold); save.MinimumSize = new Size(130, 32);
        Add("Check with Xray", () => RunAsync(CheckAsync));
        Add("Format", () => { Format(); return Task.CompletedTask; });
        Add("Cancel", () => { Close(); return Task.CompletedTask; });
        Controls.Add(editor); Controls.Add(hint); Controls.Add(bar);
        FormClosing += (_, e) =>
        {
            if (busy) { e.Cancel = true; return; }
            if (SavedBytes is null && editor.Text != shown && MessageBox.Show(this, "Discard unsaved changes?", "Editor", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) e.Cancel = true;
        };
    }

    private byte[] GetBytes() => config.ToBytes(editor.Text == shown ? config.Text : editor.Text);

    private async Task RunAsync(Func<Task> action)
    {
        busy = true; bar.Enabled = false; editor.ReadOnly = true;
        try { await action(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Configuration", MessageBoxButtons.OK, MessageBoxIcon.Error); }
        finally { busy = false; bar.Enabled = true; editor.ReadOnly = false; }
        if (SavedBytes is not null) { DialogResult = DialogResult.OK; Close(); }
    }
    private async Task SaveAsync()
    {
        var bytes = GetBytes();
        if (await validate(bytes) is { } problem &&
            MessageBox.Show(this, problem + "\n\nSave it anyway? The profile will not connect until this is fixed.", "Configuration", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        SavedBytes = bytes;
    }
    private async Task CheckAsync()
    {
        var problem = await validate(GetBytes());
        MessageBox.Show(this, problem ?? "Xray accepts this configuration.", "Configuration", MessageBoxButtons.OK, problem is null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
    }
    private void Format()
    {
        try { if (JsonNode.Parse(editor.Text) is { } json) editor.Text = ConfigJson.Format(json); }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        { MessageBox.Show(this, "Only plain JSON can be formatted. Comments, trailing commas and mistakes have to be fixed by hand first, so nothing you wrote is lost.", "Format", MessageBoxButtons.OK, MessageBoxIcon.Information); }
    }
    private Button Add(string text, Func<Task> action)
    {
        var button = new Button { Text = text, AutoSize = true };
        button.Click += async (_, _) => await action();
        bar.Controls.Add(button);
        return button;
    }
}
