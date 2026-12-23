using System.Text.Json;
using XrayDesktop.Config;
using static XrayDesktop.Checks.Check;

namespace XrayDesktop.Checks;

internal static class ProfileChecks
{
    internal static (string Name, Action Run)[] All =>
    [
        ("Added profiles keep exact bytes, get unique names and select the last", Add),
        ("Profiles follow the app when its folder moves", Move),
        ("A missing working folder falls back to the app folder", MissingFolder),
        ("Removal deletes only the app's own copies", Remove),
        ("A failed save leaves the list and its files unchanged", FailedSave),
        ("An unreadable list is reported, kept and can be replaced", Unreadable),
        ("Lists of older versions load and newer ones are refused", Versions),
        ("Subscription update keeps identity, adds and removes servers", Subscriptions)
    ];

    private static readonly byte[] A = "{ /* a */ }\n"u8.ToArray(), B = "{\"b\":1}"u8.ToArray();
    private static string[] Files(ProfileStore store) =>
        Directory.Exists(Path.Combine(store.DataDirectory, "profiles")) ? Directory.GetFiles(Path.Combine(store.DataDirectory, "profiles")) : [];

    private static void Add() => WithDirectory(root =>
    {
        var store = new ProfileStore(Path.Combine(root, "data"));
        Assert(store.Load().Profiles.Count == 0);
        var settings = store.Add(store.Load(), [new("Server", A), new("server", B)], root);
        Assert(settings.Profiles.Select(p => p.Name).SequenceEqual(new[] { "Server", "server (2)" }) && settings.ActiveId == settings.Profiles[1].Id);
        var loaded = store.Load();
        Assert(loaded.Profiles.SequenceEqual(settings.Profiles) && loaded.ActiveId == settings.ActiveId);
        Assert(ProfileStore.ReadConfig(loaded.Profiles[0].Path).SequenceEqual(A));
    });
    private static void Move() => WithDirectory(root =>
    {
        var before = Path.Combine(root, "before"); var after = Path.Combine(root, "after");
        var store = new ProfileStore(before);
        var external = Path.Combine(root, "mine.json"); File.WriteAllBytes(external, B);
        var settings = store.Add(ProfileSettings.Empty, [new("Server", A)], root);
        store.Save(settings with { Profiles = [.. settings.Profiles, new(Guid.NewGuid(), "External", external, root)] });
        Directory.Move(before, after);
        var moved = new ProfileStore(after).Load();
        Assert(moved.Profiles[0].Path.StartsWith(after, StringComparison.Ordinal) && ProfileStore.ReadConfig(moved.Profiles[0].Path).SequenceEqual(A));
        Assert(moved.Profiles[1].Path == external);
    });
    private static void MissingFolder() => WithDirectory(root =>
    {
        var profile = new Profile(Guid.NewGuid(), "x", Path.Combine(root, "x.json"), root);
        Assert(profile.ExistingWorkingDirectory("fallback") == root);
        Assert((profile with { WorkingDirectory = Path.Combine(root, "gone") }).ExistingWorkingDirectory("fallback") == "fallback");
    });
    private static void Remove() => WithDirectory(root =>
    {
        var store = new ProfileStore(Path.Combine(root, "data"));
        var external = Path.Combine(root, "mine.json"); File.WriteAllBytes(external, B);
        var settings = store.Add(ProfileSettings.Empty, [new("One", A), new("Two", A)], root);
        settings = settings with { Profiles = [.. settings.Profiles, new(Guid.NewGuid(), "External", external, root)] };
        var (next, undeleted) = store.Remove(settings, p => p.Name != "One");
        Assert(undeleted == 0 && next.Profiles.Single().Name == "One" && next.ActiveId == next.Profiles[0].Id);
        Assert(File.Exists(external) && Files(store).Single() == next.Profiles[0].Path);
        Assert(store.Remove(next, _ => true).Settings is { Profiles.Count: 0, ActiveId: null } && Files(store).Length == 0);
    });
    private static void FailedSave() => WithDirectory(root =>
    {
        var store = new ProfileStore(Path.Combine(root, "data"));
        var settings = store.Add(ProfileSettings.Empty, [new("One", A)], root);
        var list = Path.Combine(store.DataDirectory, "settings.json"); var before = File.ReadAllBytes(list);
        Throws<InvalidDataException>(() => store.Add(settings, [new("Two", B), new(new string('x', 1024 * 1024), B)], root));
        Throws<InvalidOperationException>(() => store.Add(settings, Enumerable.Repeat(new SharedProfile("n", B), ProfileStore.MaxProfiles).ToList(), root));
        Assert(File.ReadAllBytes(list).SequenceEqual(before) && Files(store).Length == 1);
    });
    private static void Unreadable() => WithDirectory(root =>
    {
        var store = new ProfileStore(root); var list = Path.Combine(root, "settings.json");
        File.WriteAllText(list, "invalid");
        Throws<JsonException>(() => store.Load());
        Assert(File.ReadAllText(list) == "invalid");
        store.SetAsideUnreadable();
        Assert(store.Load().Profiles.Count == 0 && File.ReadAllText(Directory.GetFiles(root).Single()) == "invalid");
    });
    private static void Versions() => WithDirectory(root =>
    {
        var store = new ProfileStore(root); var list = Path.Combine(root, "settings.json");
        File.WriteAllText(list, """{"Version":1,"Profiles":[],"ActiveId":null}""");
        Assert(store.Load() is { Profiles.Count: 0, Subscriptions: null });
        File.WriteAllText(list, """{"Version":2,"Profiles":[],"ActiveId":null}""");
        Assert(Throws<InvalidDataException>(() => store.Load()).Message.Contains("newer version", StringComparison.Ordinal));
    });
    private static void Subscriptions() => WithDirectory(root =>
    {
        var store = new ProfileStore(Path.Combine(root, "data"));
        var subscription = new Subscription(Guid.NewGuid(), "sub.example.com", "https://sub.example.com/list");
        var settings = store.Add(ProfileSettings.Empty, [new("Own", A)], root);
        settings = store.UpdateSubscription(settings, subscription, [new("Kept", A), new("Dropped", A)], root).Settings;
        var kept = settings.Profiles.Single(p => p.Name == "Kept");
        settings = settings with { ActiveId = kept.Id };
        var (next, undeleted) = store.UpdateSubscription(settings, subscription, [new("New", B), new("Kept", B), new("Own", B)], root);
        Assert(undeleted == 0 && next.Profiles.Select(p => p.Name).SequenceEqual(new[] { "Own", "New", "Kept", "Own (2)" }) && next.ActiveId == kept.Id);
        Assert(next.Subscriptions!.Count == 1 && ProfileStore.ReadConfig(kept.Path).SequenceEqual(B) && Files(store).Length == 4);
        var loaded = store.Load();
        Assert(loaded.Profiles.SequenceEqual(next.Profiles) && loaded.Subscriptions!.Single() == subscription);
        Assert(store.Remove(loaded, p => p.SubscriptionId == subscription.Id, s => s.Id == subscription.Id).Settings is { Profiles.Count: 1, Subscriptions.Count: 0 });
    });
}
