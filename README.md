# Xray Desktop

A small, portable Windows client for Xray. Paste a link, click **Connect**, and Windows uses your server. The official Xray-core v26.11.9 is included and verified.

Windows 11 x64 is the target; Windows 10 has not been tested. What still has to be tried by hand on a real PC is listed in the [acceptance checklist](docs/acceptance-checklist.md).

## Using it

Download the ZIP from the releases page, extract all of it to a folder you own, such as Documents, and run `XrayDesktop.exe`. Nothing else has to be installed and no administrator rights are needed. The program is not signed, so SmartScreen may warn.

1. **Add a profile.** Copy a `vless://`, `vmess://`, `trojan://` or `ss://` link (or several, one per line), or your provider's `https://` subscription address, and choose **Add > Paste link from clipboard**. You can also import a `.json`/`.jsonc` Xray configuration or drop one on the window.
2. **Click Connect.** The app starts Xray, makes one HTTPS request through it to prove that the server works, and only then points Windows at it. If the server does not answer, Windows is not touched and the window says why.
3. **Click Disconnect** or exit. Your previous Windows proxy settings are put back exactly as they were.

What else it does:

- **Finds the fastest server.** **More > Find the fastest server** sends a real request through every profile and selects the quickest one.
- **Keeps subscriptions.** **More > Update subscriptions** downloads the lists again, through the tunnel while connected. Your selected server stays selected. Edits you made to a subscription's profile are replaced by an update.
- **Switches while connected.** Choose another profile and click **Switch to…**.
- **Starts with Windows**, if you want, and connects when it opens. Both are off until you turn them on in **Settings**.
- **Never leaves Windows broken.** Your settings are recorded before the first change and restored when you disconnect, exit, log off, shut down or when Xray stops. If the app itself is killed, a small guard process restores them within seconds, and the next start does it if that failed too. If another program changed the settings meanwhile, nothing is overwritten and you are asked.
- **Notices trouble.** One small request every 20 seconds checks the connection, and a notification tells you when the server stops answering. If Xray crashes after working for a while, the app connects again once.
- **Handles busy ports.** If a local port is taken or a profile has no HTTP listener, the copy that runs is adjusted. Your profile is not changed.

Closing the window while connected keeps the connection running in the notification area.

Profiles, subscription addresses and logs contain access keys and are stored as plain text in the `data` folder next to the app, so keep that folder private. Use only profiles you trust: the app does not sandbox Xray. Only programs that follow the Windows proxy settings use the connection; this is not a VPN. There is no telemetry.

### Connections made with 0.4.0 or earlier

Profiles created from links by those versions looked up site names on your own network to decide what goes through the server. That shows the names to the network, and forged answers could send blocked sites around the tunnel. Remove such a profile and paste its link again to get the corrected rules.

### If the internet stops working

Start the app again as the same Windows user; it restores your settings before anything else. If a yellow notice appears, choose **Restore my previous settings** or **Review…**. If that does not help, set your proxy by hand in **Settings > Network & internet > Proxy**.

The record of your original settings is `%LOCALAPPDATA%\XrayDesktop\ProxyRecovery\pending.dpapi`. It is encrypted for your Windows account. Keep it until your settings are right; the app removes it after a verified restore.

## Developing

[SDD.md](SDD.md) is the design. The code is C# on .NET 10 with WinForms and no third-party packages.

- `src/XrayDesktop/`: the app
- `tests/XrayDesktop.Checks/`: console checks without a framework
- `scripts/`: build, packaging and release
- `examples/`: a synthetic configuration

On Windows x64 with PowerShell 7 and the SDK pinned in `global.json`:

```powershell
pwsh -NoProfile -File ./scripts/Build.ps1
```

This builds with warnings as errors, runs the checks, downloads and verifies the pinned Xray release, runs the integration checks against it, and writes the ZIP and its checksum to `artifacts/dist`. The checks never change the Windows proxy and contact no public server.

| Variable | Effect |
|---|---|
| `XRAY_TEST_CORE` | Path of an already verified `xray.exe` with its geodata; otherwise `Build.ps1` downloads it |
| `XRAY_REQUIRE_TEST_CORE=1` | Fail instead of skipping when the real core is missing |
| `XRAY_TEST_WININET_READ=1` | Also read the real Windows proxy settings, without printing them |
| `XRAY_TEST_UI=1` | Also build the main window, hidden |

CI sets the last three. `scripts/XrayDistribution.psm1` is the only place that pins the Xray version and hashes. See [CI and releases](docs/ci-release.md).

Never commit private configurations, credentials, binaries, geodata or logs. No license has been selected yet.
