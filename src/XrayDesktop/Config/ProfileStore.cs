using System.Globalization;
using System.Text.Json;
using XrayDesktop.Storage;

namespace XrayDesktop.Config;

// A server list published by a provider. The address usually contains the user's
// access key, so it is as private as the profiles themselves.
internal sealed record Subscription(Guid Id, string Name, string Url);
internal sealed record Profile(Guid Id, string Name, string Path, string WorkingDirectory, Guid? SubscriptionId = null)
{
    // Relative paths in a configuration resolve against the folder it came from.
    // That folder may be gone (a cleaned download, a USB drive, a moved app).
    internal string ExistingWorkingDirectory(string fallback) => Directory.Exists(WorkingDirectory) ? WorkingDirectory : fallback;
}
internal sealed record ProfileSettings(int Version, IReadOnlyList<Profile> Profiles, Guid? ActiveId, IReadOnlyList<Subscription>? Subscriptions = null)
{
    internal const int CurrentVersion = 1;
    internal static ProfileSettings Empty { get; } = new(CurrentVersion, [], null);
}

internal sealed class ProfileStore(string dataDirectory)
{
    internal const int MaxConfigBytes = 10 * 1024 * 1024, MaxProfiles = 500;
    private const int MaxSettingsBytes = 1024 * 1024;
    internal string DataDirectory { get; } = Path.GetFullPath(dataDirectory);
    private string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    internal ProfileSettings Load()
    {
        byte[] bytes;
        try { bytes = AtomicFile.ReadBounded(SettingsPath, MaxSettingsBytes); }
        catch (FileNotFoundException) { return ProfileSettings.Empty; }
        catch (DirectoryNotFoundException) { return ProfileSettings.Empty; }
        var settings = JsonSerializer.Deserialize<ProfileSettings>(bytes) ?? throw new InvalidDataException("Invalid profile settings.");
        Validate(settings);
        return settings with { Profiles = settings.Profiles.Select(Relocate).ToList() };
    }

    private static void Validate(ProfileSettings settings)
    {
        if (settings.Version > ProfileSettings.CurrentVersion)
            throw new InvalidDataException("The profile list was saved by a newer version of Xray Desktop. Open it with that version. Nothing was changed.");
        if (settings.Version != ProfileSettings.CurrentVersion || settings.Profiles is null || settings.Profiles.Count > MaxProfiles ||
            settings.Profiles.Any(p => p is null || p.Id == Guid.Empty || string.IsNullOrWhiteSpace(p.Name) ||
                string.IsNullOrWhiteSpace(p.Path) || !Path.IsPathFullyQualified(p.Path) ||
                string.IsNullOrWhiteSpace(p.WorkingDirectory) || !Path.IsPathFullyQualified(p.WorkingDirectory)) ||
            settings.Profiles.Select(p => p.Id).Distinct().Count() != settings.Profiles.Count ||
            (settings.Subscriptions ?? []).Any(s => s is null || s.Id == Guid.Empty || string.IsNullOrWhiteSpace(s.Name) || string.IsNullOrWhiteSpace(s.Url)))
            throw new InvalidDataException("Invalid profile settings. Existing settings were not changed.");
    }

    // The app is portable: its folder can be moved, renamed or copied. A profile
    // the app saved itself is always the one next to this copy of the app.
    private Profile Relocate(Profile profile)
    {
        var local = ManagedPath(profile.Id);
        return Path.GetFileName(profile.Path).Equals(Path.GetFileName(local), StringComparison.OrdinalIgnoreCase) && File.Exists(local)
            ? profile with { Path = local } : profile;
    }

    internal void Save(ProfileSettings settings)
    {
        Validate(settings);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(settings, new JsonSerializerOptions { WriteIndented = true });
        if (bytes.Length > MaxSettingsBytes) throw new InvalidDataException("Profile settings exceed 1 MiB; remove references or shorten paths/names.");
        AtomicFile.Write(SettingsPath, bytes);
    }

    // Makes room for a new list without destroying one that cannot be read.
    internal void SetAsideUnreadable()
    {
        if (File.Exists(SettingsPath)) AtomicFile.SetAside(SettingsPath);
    }

    // Every change below writes the new configurations first, then the list, and
    // deletes last. A failure leaves the previous list valid and complete.

    // The last profile added becomes the selected one.
    internal ProfileSettings Add(ProfileSettings current, IReadOnlyList<SharedProfile> items, string workingDirectory)
    {
        var profiles = current.Profiles.ToList();
        RequireRoom(profiles.Count + items.Count);
        var created = new List<Profile>();
        try
        {
            foreach (var item in items)
            {
                var profile = Create(UniqueName(item.Name, profiles), item.Config, workingDirectory, null);
                created.Add(profile); profiles.Add(profile);
            }
            var next = current with { Profiles = profiles, ActiveId = created.Count > 0 ? created[^1].Id : current.ActiveId };
            Save(next);
            return next;
        }
        catch { Delete(created); throw; }
    }

    // Undeleted counts configuration files that could not be removed from disk.
    internal (ProfileSettings Settings, int Undeleted) Remove(ProfileSettings current, Func<Profile, bool> match, Func<Subscription, bool>? matchSubscription = null)
    {
        var removed = current.Profiles.Where(match).ToList();
        var kept = current.Profiles.Except(removed).ToList();
        var next = current with
        {
            Profiles = kept,
            ActiveId = SelectExisting(kept, current.ActiveId),
            Subscriptions = matchSubscription is null ? current.Subscriptions : (current.Subscriptions ?? []).Where(s => !matchSubscription(s)).ToList()
        };
        Save(next);
        return (next, Delete(removed));
    }

    // Replaces the servers of one subscription, adding it when it is new. A server
    // that keeps its name keeps its identity, so the selection survives an update.
    internal (ProfileSettings Settings, int Undeleted) UpdateSubscription(ProfileSettings current, Subscription subscription, IReadOnlyList<SharedProfile> items, string workingDirectory)
    {
        var outdated = current.Profiles.Where(p => p.SubscriptionId == subscription.Id).ToList();
        var profiles = current.Profiles.Except(outdated).ToList();
        RequireRoom(profiles.Count + items.Count);
        var created = new List<Profile>();
        ProfileSettings next;
        try
        {
            foreach (var item in items)
            {
                var name = UniqueName(item.Name, profiles);
                var profile = outdated.FirstOrDefault(p => p.Name == name);
                if (profile is null) { profile = Create(name, item.Config, workingDirectory, subscription.Id); created.Add(profile); }
                else { outdated.Remove(profile); SaveConfig(profile.Path, item.Config); }
                profiles.Add(profile);
            }
            var subscriptions = (current.Subscriptions ?? []).Where(s => s.Id != subscription.Id).Append(subscription).ToList();
            next = current with { Profiles = profiles, ActiveId = SelectExisting(profiles, current.ActiveId), Subscriptions = subscriptions };
            Save(next);
        }
        catch { Delete(created); throw; }
        return (next, Delete(outdated));
    }

    private Profile Create(string name, byte[] bytes, string workingDirectory, Guid? subscription)
    {
        var id = Guid.NewGuid();
        var path = ManagedPath(id);
        SaveConfig(path, bytes);
        return new(id, name, path, Path.GetFullPath(workingDirectory), subscription);
    }

    // Only the copies this app created are deleted; a referenced external file never is.
    private int Delete(IEnumerable<Profile> profiles)
    {
        var managed = Path.GetFullPath(Path.Combine(DataDirectory, "profiles")) + Path.DirectorySeparatorChar;
        var failed = 0;
        foreach (var profile in profiles.Where(p => Path.GetFullPath(p.Path).StartsWith(managed, StringComparison.OrdinalIgnoreCase)))
        {
            try { File.Delete(profile.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed++; }
        }
        return failed;
    }

    // Providers often give every server the same name; the list must tell them apart.
    private static string UniqueName(string name, IReadOnlyCollection<Profile> taken)
    {
        name = name.Trim();
        var unique = name;
        for (var suffix = 2; taken.Any(p => p.Name.Equals(unique, StringComparison.CurrentCultureIgnoreCase)); suffix++)
            unique = string.Create(CultureInfo.InvariantCulture, $"{name} ({suffix})");
        return unique;
    }
    private static Guid? SelectExisting(IReadOnlyList<Profile> profiles, Guid? id) =>
        profiles.Any(p => p.Id == id) ? id : profiles.Count > 0 ? profiles[0].Id : null;
    private static void RequireRoom(int count)
    {
        if (count > MaxProfiles) throw new InvalidOperationException($"That would be more than {MaxProfiles} profiles. Remove some first.");
    }

    private string ManagedPath(Guid id) => Path.Combine(DataDirectory, "profiles", $"{id:N}.json");
    internal static byte[] ReadConfig(string path) => AtomicFile.ReadBounded(path, MaxConfigBytes);
    internal static void SaveConfig(string path, byte[] bytes)
    {
        if (bytes.Length > MaxConfigBytes) throw new InvalidDataException("Configuration exceeds 10 MiB.");
        AtomicFile.Write(path, bytes);
    }
}
