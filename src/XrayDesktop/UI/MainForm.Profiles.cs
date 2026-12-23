using System.Runtime.InteropServices;
using XrayDesktop.App;
using XrayDesktop.Config;
using XrayDesktop.Diagnostics;

namespace XrayDesktop.UI;

// Adding, choosing, testing, editing and removing profiles.
internal sealed partial class MainForm
{
    private sealed record ProfileItem(Profile Profile, string Text)
    {
        public override string ToString() => Text;
    }
    private readonly Dictionary<Guid, ServerResult> results = [];
    private bool selecting;
    private Profile? Selected => (profiles.SelectedItem as ProfileItem)?.Profile;
    private IReadOnlyList<Subscription> Subscriptions => settings.Subscriptions ?? [];

    private void RefreshProfiles()
    {
        updating = true;
        profiles.BeginUpdate();
        try
        {
            profiles.Items.Clear();
            foreach (var profile in settings.Profiles) profiles.Items.Add(new ProfileItem(profile, Caption(profile)));
            profiles.SelectedIndex = settings.Profiles.Count == 0 ? -1 : Math.Max(0, settings.Profiles.ToList().FindIndex(p => p.Id == settings.ActiveId));
        }
        finally { profiles.EndUpdate(); updating = false; }

        string Caption(Profile profile) => !results.TryGetValue(profile.Id, out var result) ? profile.Name :
            result.Milliseconds is { } ms ? $"{profile.Name}  ({ms} ms)" : $"{profile.Name}  (no answer)";
    }

    // The list stays enabled meanwhile, so the keyboard focus is not lost and
    // quick arrow presses are all saved in the end.
    private async Task SelectProfileAsync()
    {
        if (updating || busy || selecting) return;
        selecting = true;
        try
        {
            Guid? saved;
            do
            {
                var id = saved = Selected?.Id;
                await RunAsync(async token =>
                {
                    if (ConfirmListReplacement()) await SaveSettingsAsync(settings with { ActiveId = id });
                    await InspectAsync(token);
                });
            } while (!closing && Selected?.Id != saved);
        }
        finally { selecting = false; Render(); }
    }

    private async Task SaveSettingsAsync(ProfileSettings next)
    {
        await Task.Run(() => store.Save(next));
        settings = next;
    }
    private async Task AdoptAsync(ProfileSettings next, CancellationToken token)
    {
        settings = next; RefreshProfiles(); await InspectAsync(token);
    }

    // False when the user wants to keep an unreadable list, so nothing may be saved.
    private bool ConfirmListReplacement()
    {
        if (!settingsUnreadable) return true;
        if (MessageBox.Show(this, "Your saved profile list could not be read. Start a new list?\n\nThe unreadable file is kept in the data folder under another name.", "Profiles", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
        store.SetAsideUnreadable();
        settingsUnreadable = false;
        return true;
    }

    private async Task InspectAsync(CancellationToken token)
    {
        diagnostics.SetTargets([]);
        if (Selected is not { } profile) return;
        try
        {
            var bytes = await Task.Run(() => ProfileStore.ReadConfig(profile.Path), token);
            diagnostics.SetTargets(await Task.Run(() => RemoteDiscovery.Discover(bytes), token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        { lastError = $"The configuration file of '{profile.Name}' cannot be read: {ex.Message}"; }
    }
    private void RequireDisconnected()
    {
        if (connection.Active || session.HasChild) throw new InvalidOperationException("Disconnect first, then change your profiles.");
    }
    private Profile RequireProfile() => Selected ?? throw new InvalidOperationException("Add a profile first.");

    private async Task<string?> FindProblemAsync(string subject, byte[] bytes, string directory, CancellationToken token)
    {
        var result = await Task.Run(() => session.ValidateAsync(bytes, directory, token), token);
        return result.ExitCode == 0 ? null : SessionController.Rejection(subject, result);
    }
    private async Task AddAsync(IReadOnlyList<SharedProfile> items, string directory, CancellationToken token)
    {
        if (!ConfirmListReplacement()) return;
        await AdoptAsync(await Task.Run(() => store.Add(settings, items, directory)), token);
        session.Log.Add("app", $"Added {items.Count} profile(s).");
    }

    private async Task PasteAsync(CancellationToken token)
    {
        string text;
        try { text = Clipboard.ContainsText() ? Clipboard.GetText().Trim() : ""; }
        catch (ExternalException ex) { throw new InvalidOperationException("Another program is using the clipboard. Try again.", ex); }
        if (SubscriptionClient.TryParse(text, out var address)) { await AddSubscriptionAsync(address, token); return; }
        RequireDisconnected();
        if (!ShareLink.LooksLikeLink(text))
            throw new InvalidOperationException("The clipboard has no vless://, vmess://, trojan:// or ss:// link and no https:// subscription address. Copy the link first, then try again.");
        var parsed = await Task.Run(() => ShareLink.ParseMany(text), token);
        foreach (var item in parsed)
            if (await FindProblemAsync($"'{item.Name}'", item.Config, AppContext.BaseDirectory, token) is { } problem) throw new InvalidDataException(problem);
        await AddAsync(parsed, AppContext.BaseDirectory, token);
    }
    private async Task ImportAsync(CancellationToken token)
    {
        using var dialog = new OpenFileDialog { Filter = "Xray configuration (*.json;*.jsonc)|*.json;*.jsonc|All files (*.*)|*.*", CheckFileExists = true };
        if (dialog.ShowDialog(this) == DialogResult.OK) await ImportFileAsync(dialog.FileName, token);
    }
    private async Task ImportFileAsync(string path, CancellationToken token)
    {
        RequireDisconnected();
        var name = Path.GetFileNameWithoutExtension(path); var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var bytes = await Task.Run(() => ProfileStore.ReadConfig(path), token);
        if (await FindProblemAsync($"'{name}'", bytes, directory, token) is { } problem) throw new InvalidDataException(problem);
        await AddAsync([new(name, bytes)], directory, token);
    }
    private async Task NewAsync(CancellationToken token)
    {
        RequireDisconnected();
        if (TextPrompt.Ask(this, "Create profile", "Name for the new profile:", "My profile") is not { } name) return;
        var template = "{\n  \"inbounds\": [],\n  \"outbounds\": []\n}\n"u8.ToArray();
        if (Edit(template, AppContext.BaseDirectory, token) is { } saved) await AddAsync([new(name, saved)], AppContext.BaseDirectory, token);
    }
    private async Task EditAsync(CancellationToken token)
    {
        RequireDisconnected();
        var profile = RequireProfile();
        var bytes = await Task.Run(() => ProfileStore.ReadConfig(profile.Path), token);
        if (Edit(bytes, profile.ExistingWorkingDirectory(AppContext.BaseDirectory), token) is not { } saved || bytes.AsSpan().SequenceEqual(saved)) return;
        await Task.Run(() =>
        {
            if (!ProfileStore.ReadConfig(profile.Path).AsSpan().SequenceEqual(bytes)) throw new IOException("The file was changed by another program while you were editing it, so your edit was not saved. Open it again.");
            ProfileStore.SaveConfig(profile.Path, saved);
        }, token);
        results.Remove(profile.Id);
        await AdoptAsync(settings, token);
    }
    private byte[]? Edit(byte[] bytes, string directory, CancellationToken token)
    {
        using var editor = new ConfigEditorForm(bytes, content => FindProblemAsync("This", content, directory, token));
        return editor.ShowDialog(this) == DialogResult.OK ? editor.SavedBytes : null;
    }
    private async Task RenameAsync(CancellationToken token)
    {
        var profile = RequireProfile();
        if (TextPrompt.Ask(this, "Rename profile", "New name:", profile.Name) is not { } name || name == profile.Name || !ConfirmListReplacement()) return;
        var next = settings with { Profiles = settings.Profiles.Select(p => p.Id == profile.Id ? p with { Name = name } : p).ToList() };
        await SaveSettingsAsync(next);
        await AdoptAsync(next, token);
    }

    private async Task RemoveAsync(CancellationToken token)
    {
        RequireDisconnected();
        var profile = RequireProfile();
        var again = profile.SubscriptionId is null ? "" : " It comes back when you update its subscription.";
        if (Ask($"Remove '{profile.Name}'?{again}", "Remove profile")) await RemoveAsync(p => p.Id == profile.Id, null, token);
    }
    private async Task RemoveSubscriptionAsync(CancellationToken token)
    {
        RequireDisconnected();
        if (Subscriptions.FirstOrDefault(s => s.Id == Selected?.SubscriptionId) is not { } subscription) return;
        var count = settings.Profiles.Count(p => p.SubscriptionId == subscription.Id);
        if (Ask($"Remove the subscription '{subscription.Name}' and its {count} profile(s)?", "Remove subscription"))
            await RemoveAsync(p => p.SubscriptionId == subscription.Id, s => s.Id == subscription.Id, token);
    }
    private async Task ClearProfilesAsync(CancellationToken token)
    {
        RequireDisconnected();
        if (Ask("Remove every profile and subscription? Files you imported stay where they are; only the app's own copies are deleted.", "Remove all profiles") && ConfirmListReplacement())
            await RemoveAsync(_ => true, _ => true, token);
    }
    private async Task RemoveAsync(Func<Profile, bool> match, Func<Subscription, bool>? matchSubscription, CancellationToken token)
    {
        var (next, undeleted) = await Task.Run(() => store.Remove(settings, match, matchSubscription));
        await AdoptAsync(next, token);
        ReportUndeleted(undeleted);
    }
    private void ReportUndeleted(int count)
    {
        if (count > 0) lastError = $"{count} configuration file(s) could not be deleted because another program is using them. Delete them by hand from the folder {Path.Combine(DataDirectory, "profiles")}; they contain server credentials.";
    }
    private bool Ask(string question, string title) =>
        MessageBox.Show(this, question, title, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;

    // ---- Subscriptions ---------------------------------------------------------------

    private async Task AddSubscriptionAsync(Uri address, CancellationToken token)
    {
        var known = Subscriptions.FirstOrDefault(s => s.Url == address.AbsoluteUri);
        if (known is null && !Ask($"Add the server list from {address.Host}? The app downloads it now, and again whenever you choose More > Update subscriptions.", "Add subscription")) return;
        if (!ConfirmListReplacement()) return;
        await UpdateSubscriptionAsync(known ?? new(Guid.NewGuid(), address.Host, address.AbsoluteUri), token);
    }
    private async Task UpdateSubscriptionsAsync(CancellationToken token)
    {
        if (Subscriptions.Count == 0) throw new InvalidOperationException("You have no subscription yet. Copy the https:// address from your provider and choose Add > Paste link from clipboard.");
        var failures = new List<string>();
        foreach (var subscription in Subscriptions.ToList())
        {
            // One provider being down must not keep the others from updating.
            try { await UpdateSubscriptionAsync(subscription, token); }
            catch (Exception ex) when (!token.IsCancellationRequested) { session.Log.Add("error", ex.ToString()); failures.Add(ErrorText.Describe(ex)); }
        }
        if (failures.Count > 0) lastError = "Not updated; the previous servers are kept. " + string.Join(" ", failures);
    }
    private async Task UpdateSubscriptionAsync(Subscription subscription, CancellationToken token)
    {
        ShowActivity($"Downloading the server list from {subscription.Name}…");
        var tunnel = connection.Active ? session.ActiveEndpoint : null;
        var list = await Task.Run(() => SubscriptionClient.DownloadAsync(new Uri(subscription.Url), tunnel, token), token);
        var (next, undeleted) = await Task.Run(() => store.UpdateSubscription(settings, subscription, list.Profiles, AppContext.BaseDirectory));
        results.Clear();
        await AdoptAsync(next, token);
        ReportUndeleted(undeleted);
        session.Log.Add("app", $"{subscription.Name}: {list.Profiles.Count} server(s)" + (list.Skipped > 0 ? $", {list.Skipped} not usable with Xray skipped." : "."));
    }

    // ---- Speed ------------------------------------------------------------------------

    private async Task FindFastestAsync(CancellationToken token)
    {
        RequireDisconnected();
        if (settings.Profiles.Count == 0) throw new InvalidOperationException("Add a profile first.");
        await CheckCoreAsync(token);
        results.Clear();
        var total = settings.Profiles.Count;
        ShowActivity($"Testing {total} server(s)…");
        var progress = new Progress<ServerResult>(result =>
        {
            results[result.Profile.Id] = result;
            if (result.Problem is { } problem) session.Log.Add("test", $"{result.Profile.Name}: {problem}");
            ShowActivity($"Tested {results.Count} of {total} servers…");
        });
        try { await tester.RunAsync(settings.Profiles, new Uri(probe.Https), progress, token); }
        finally { RefreshProfiles(); }
        if (ServerTester.Fastest(results.Values) is not { } fastest)
            throw new InvalidOperationException($"None of the {total} server(s) answered. Check your internet first. If it works, the servers are blocked or expired; the Logs tab has the reason for each one.");
        if (!ConfirmListReplacement()) return;
        await SaveSettingsAsync(settings with { ActiveId = fastest.Profile.Id });
        await AdoptAsync(settings, token);
        session.Log.Add("app", $"Fastest server: '{fastest.Profile.Name}' ({fastest.Milliseconds} ms).");
    }
}
