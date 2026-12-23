using XrayDesktop.Config;

namespace XrayDesktop.Windows;

internal enum ProxyState { Unavailable, Unmanaged, External, Managed, RecoveryRequired, Conflict, UnreadableRecord }
internal sealed record ProxyStatus(ProxyState State, string Detail, ProxySettings? Current = null, ProxyJournal? Journal = null);

// No network I/O and no unconditional restore: any third-party change requires a
// fresh user decision. The lock lets Windows shutdown restore the proxy while a
// command is still running on another thread.
internal sealed class ProxyController(ISystemProxy system, IProxyJournalStore store)
{
    private readonly Lock sync = new();
    private Guid? ownedId;
    internal ProxyStatus Status { get; private set; } = new(ProxyState.Unavailable, "Not checked");

    internal ProxyStatus Inspect()
    {
        lock (sync) return Status = Observe();
    }

    private ProxyStatus Observe()
    {
        ProxyJournal? journal = null;
        var readable = true;
        try { journal = store.Load(); }
        catch (Exception) { readable = false; }
        ProxySettings current;
        try { current = system.Read(); }
        catch (Exception)
        {
            if (!readable) return Unreadable(null);
            return new(journal is null ? ProxyState.Unavailable : ProxyState.RecoveryRequired, "Cannot read the Windows proxy settings; no changes permitted.", Journal: journal);
        }
        if (!readable) return Unreadable(current);
        if (journal is null)
        {
            ownedId = null;
            return current.External ? new(ProxyState.External, "External proxy or automatic configuration", current) : new(ProxyState.Unmanaged, "No active proxy", current);
        }
        if (current == journal.Original) return new(ProxyState.RecoveryRequired, "Original settings present; verify notification and finish recovery.", current, journal);
        if (current != journal.Applied) return new(ProxyState.Conflict, "Windows settings changed outside this transaction; review required.", current, journal);
        return ownedId == journal.Id
            ? new(ProxyState.Managed, "Managed Windows proxy", current, journal)
            : new(ProxyState.RecoveryRequired, "Interrupted proxy transaction", current, journal);

        static ProxyStatus Unreadable(ProxySettings? current) =>
            new(ProxyState.UnreadableRecord, "The saved record of your previous proxy settings cannot be read, so they cannot be restored automatically.", current);
    }

    internal ProxySettings PrepareAcquire()
    {
        lock (sync)
        {
            RequireNoPending();
            system.EnsureWritable();
            return system.Read();
        }
    }

    internal void Acquire(ProxySettings reviewed, Inbound endpoint, Action verifyOwner)
    {
        if (endpoint.Protocol != "http" || !endpoint.IsAnonymousLoopback)
            throw new InvalidOperationException("A verified unauthenticated HTTP loopback endpoint is required.");
        lock (sync)
        {
            try
            {
                RequireNoPending();
                system.EnsureWritable();
                if (system.Read() != reviewed) throw new InvalidOperationException("The Windows proxy settings changed while connecting. Try again.");
                reviewed.Validate();
                var applied = new ProxySettings(ProxySettings.Direct | ProxySettings.Manual, endpoint.HostPort, ProxySettings.ManagedBypass, reviewed.Pac);
                if (applied == reviewed) throw new InvalidOperationException($"Windows is already set to the proxy {endpoint.HostPort}, and not by this app. Turn that proxy off in Windows Settings > Network & internet > Proxy, then connect again.");
                verifyOwner();
                var journal = new ProxyJournal(1, Guid.NewGuid(), store.UserSid, DateTimeOffset.UtcNow, reviewed, applied, "prepared");
                store.Create(journal); // durable intent before any OS mutation
                var writeAttempted = false;
                try
                {
                    if (system.Read() != reviewed) throw new InvalidOperationException("The Windows proxy settings changed while connecting. Try again.");
                    verifyOwner();
                    if (system.Read() != reviewed) throw new InvalidOperationException("The Windows proxy settings changed while connecting. Try again.");
                    writeAttempted = true;
                    system.Write(applied);
                    system.Refresh();
                    if (system.Read() != applied) throw new InvalidOperationException("Windows did not accept the new proxy settings. Another program may be controlling them.");
                    verifyOwner();
                    ownedId = journal.Id;
                }
                catch
                {
                    // Restore only exact original/applied values. Mixed or external state
                    // remains journaled; a failed write is not proof of ownership.
                    try { if (writeAttempted) Restore(); else store.Delete(); } catch (Exception) { /* Inspect exposes retained recovery. */ }
                    throw;
                }
            }
            finally { Inspect(); }
        }
    }

    // Used at startup, disconnect, exit and unexpected child exit. Does nothing
    // when there is no journal, so an unrelated localhost proxy is never changed.
    internal void Restore() => Resolve(null, keepCurrent: false);

    // Reviewed conflict resolution. Reject even a second external change that
    // happened while the confirmation dialog was open.
    internal void ResolveReviewed(ProxyStatus reviewed, bool keepCurrent)
    {
        if (reviewed.Current is null || reviewed.Journal is null) throw new InvalidOperationException("Read the pending transaction before resolving it.");
        Resolve(reviewed, keepCurrent);
    }

    // The user confirmed that the unreadable record may be given up. It is renamed,
    // not deleted, and Windows settings are not touched.
    internal void SetAsideUnreadableRecord()
    {
        lock (sync)
        {
            try
            {
                if (Observe().State != ProxyState.UnreadableRecord) throw new InvalidOperationException("The saved proxy record can be read again; review it again.");
                store.SetAside();
                ownedId = null;
            }
            finally { Inspect(); }
        }
    }

    private void RequireNoPending()
    {
        if (store.Load() is not null) throw new InvalidOperationException("Resolve the pending proxy recovery first.");
    }

    private void Resolve(ProxyStatus? reviewed, bool keepCurrent)
    {
        lock (sync)
        {
            try
            {
                var journal = store.Load();
                if (journal is null)
                {
                    if (reviewed is not null) throw new InvalidOperationException("There is nothing left to restore.");
                    ownedId = null; return;
                }
                var current = system.Read();
                if (reviewed is not null && (reviewed.Journal != journal || reviewed.Current != current))
                    throw new InvalidOperationException("The proxy settings changed since you reviewed them; review them again.");
                if (keepCurrent)
                {
                    // Explicit relinquishment, not restoration. Do not write Windows settings.
                    store.Delete(); ownedId = null; return;
                }
                if (current != journal.Original && current != journal.Applied && reviewed is null)
                    throw new InvalidOperationException("Another program changed the Windows proxy settings; review them before restoring.");
                if (current != journal.Original)
                {
                    system.EnsureWritable();
                    if (system.Read() != current) throw new InvalidOperationException("The proxy settings changed while restoring them. Try again.");
                    system.Write(journal.Original);
                }
                // Retry notification even if a previous restoration wrote the original
                // values but failed to notify/verify. Do not clear the journal early.
                system.Refresh();
                if (system.Read() != journal.Original) throw new InvalidOperationException("Your previous Windows proxy settings could not be verified after restoring them.");
                store.Delete(); ownedId = null;
            }
            finally { Inspect(); }
        }
    }
}
