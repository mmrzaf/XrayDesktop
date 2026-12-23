using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;

namespace XrayDesktop.Windows;

// A second copy of this executable that outlives a crashed or killed GUI and
// puts the recorded Windows proxy back. It acts only on the journal it was told
// about and never overrides settings changed by someone else.
internal static class ProxyGuard
{
    // The caller ends the returned process once the proxy is restored. Null when
    // the guard could not start.
    internal static Process? Launch(Guid journalId)
    {
        if (Environment.ProcessPath is not { } executable) return null;
        var info = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--guard");
        info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        info.ArgumentList.Add(journalId.ToString("N"));
        try { return Process.Start(info); }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) { return null; }
    }

    internal static int Run(int parentId, Guid journalId)
    {
        try { using var parent = Process.GetProcessById(parentId); parent.WaitForExit(); }
        catch (ArgumentException) { /* Parent already gone. */ }
        var controller = new ProxyController(new SystemProxy(), ProxyRecovery.ForCurrentUser());
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                var status = controller.Inspect();
                if (status.Journal is null || status.Journal.Id != journalId || status.State == ProxyState.Conflict) return 0;
                controller.Restore();
                return 0;
            }
            catch (Exception) { Thread.Sleep(1000); }
        }
        return 1;
    }
}
