# Xray Desktop — Software Design Document

**Document revision:** 1.1 · 2026-12-23  
**Product:** Xray Desktop (working name) · **Release scope:** v1.0  
**Platform:** Windows x64 · **Stack:** C# / .NET 10 LTS / WinForms  
**Core baseline:** Xray-core v26.11.9 (official release of 2026-11-09)  
**Status:** Implemented. Automated checks run in Windows CI; manual acceptance is recorded in `docs/acceptance-checklist.md`.

## 1. Purpose and principles

A small, portable desktop client for Xray. The release bundles the official Windows x64 `xray.exe` and its geodata. The user pastes a share link or subscription address, or imports a complete Xray configuration, and clicks Connect; the app starts the core, proves that the server works, and only then points Windows at it.

- Xray owns protocols, transport, routing, DNS and config semantics. The GUI does not implement VLESS or recreate the core schema.
- Keep the user's config intact unless they explicitly edit and save it. The copy that runs may get a local HTTP listener added or a busy port moved, and the main screen says so; routing is never rewritten.
- Core process state, local listener readiness, system proxy ownership, and remote connectivity are distinct facts.
- Prefer conservative failure behavior, clear explanations and a recoverable Windows proxy over automatic magic.
- No accounts, telemetry, ads, embedded web frontend, administrator privileges in normal operation, or installed development/runtime tools on the end-user machine.

## 2. Scope

| ID | Requirement |
|---|---|
| F01 | Detect the bundled adjacent xray.exe; retrieve version and test availability |
| F02 | Import, create, edit, format and save raw JSON or JSONC; multiple profiles |
| F03 | Validate with Xray; start and stop the owned core |
| F04 | Discover local HTTP/SOCKS inbounds; add or move a listener in the run copy when needed |
| F05 | One switch: the Windows user proxy is set only after a request through the server succeeded |
| F06 | Restore original settings, journal recovery, crash guard, detect unexpected exit |
| F07 | Live stdout/stderr, error details, bounded session history |
| F08 | Diagnostics with durations, explicit direct/proxy paths, export preview |
| F09 | System tray, reopen window, explicit exit, status indicators |
| F10 | Remember profile selection and preferences; clear local data |
| F11 | Share links (`vless`, `vmess`, `trojan`, `ss`) to complete configurations |
| F12 | Subscriptions: add from an `https://` address, update and remove on request |
| F13 | Find the fastest server by a real request through each profile |
| F14 | Choose another profile while connected and switch to it |
| F15 | Optional: start with Windows (current user), connect when the app opens |

Out of scope: TUN, WFP, VPN/driver, kill switch, WinHTTP machine proxy, remote management, service installation, automatic failover to another server, automatic subscription updates, core downloads/updates, traffic counters, multiple simultaneous connections, mobile/macOS/Linux. No guarantee that apps that ignore Windows proxy settings are tunneled. The GUI is not an anonymity or leak-prevention product.

## 3. Compatibility and deployment

- Windows 11 x64 is the primary test platform. Windows 10 x64 is a compatibility target only for editions/builds supported by .NET 10; verify on a representative supported Windows 10 system before claiming support. No ARM64-native or x86 builds in v1.
- Build `net10.0-windows`, WinForms, self-contained `win-x64`, single-file publish; no third-party runtime packages. No trimming, Native AOT or ReadyToRun initially. Include native runtime libraries for self-extraction; Windows may use its temporary extraction directory. No separate .NET installation.
- Reference core is v26.11.9. Warn on other recognized versions, allow explicit use if validation works; unsupported versions are not certified. Detect version using the executable, not filename. Never claim compatibility simply because version parsing succeeded.
- The release bundles the officially published, checksum-verified Xray-core v26.11.9 Windows x64 executable with its GeoIP and GeoSite data. The application never downloads, updates or replaces the core automatically. Manual replacement of the adjacent executable or geodata remains possible; unsupported files are not certified. Missing files surface a clear error or Xray's actual validation error.
- The portable ZIP contains the GUI executable, the unmodified Xray executable and geodata, README/quick start, example direct-only configuration, third-party notices and licenses, and a SHA-256 manifest, with no credentials or real server configuration. Unsigned builds may trigger Windows SmartScreen; signing is not included in v1.

Expected folder after extraction:

```text
XrayDesktop/
  XrayDesktop.exe
  xray.exe                        # bundled official v26.11.9
  geoip.dat                       # bundled
  geosite.dat                     # bundled
  README.txt
  THIRD-PARTY-NOTICES.txt
  SHA256SUMS.txt
  licenses/
  examples/
    direct-test.json  # no remote credentials
  data/               # created on demand
    settings.json     # profile list and subscriptions
    desktop.json      # window and startup preferences
    diagnostics.json  # test addresses and timeout
    profiles/         # one configuration per profile
    runtime/          # the configuration in use; removed when it ends
```

Portable data is stored beside the app; writable folder required. If read-only, explain how to move the app rather than silently saving elsewhere. The folder can be moved or copied: managed profiles are found next to the app that reads them. Exceptions: the optional start-with-Windows entry is in the current user's `Run` registry key, and recovery state and per-user mutex live independently of the portable directory to allow recovery from another copy. Recovery location: `%LOCALAPPDATA%\XrayDesktop\ProxyRecovery` (per-user ACL, DPAPI, no profile credentials). Do not run from a shared/untrusted folder.

## 4. GUI and interaction

One resizable main form using standard WinForms controls; minimum practical size about 640×520, DPI-aware, keyboard accessible. The default screen is built for someone who only wants to be connected; everything technical lives on other tabs or behind **More**.

```text
 [ Connect ] [ Logs ] [ Diagnostics ] [ Settings ]
 (error banner, when any)  [Run diagnostics] [Open logs] [Dismiss]
 (Windows proxy notice, when any)  [Restore my previous settings] [Review…]

   ● Connected
     Windows apps use “Home” · 12 min 05 s
   [            Disconnect            ]
   Profile [ Home v ] [Add ▾] [More ▾]
```

- **Connect tab.** One status (not connected, connecting, connected, connected but not used by Windows, connection problem, disconnecting) and one large button. While connected, a hint shows the local addresses other programs can use and what was adjusted for this run. **Add** offers *Paste link from clipboard* (share links, one per line, or an `https://` subscription address), *Import file…* (also by drag and drop) and *Create manually…*. **More** offers *Find the fastest server*, *Update subscriptions*, edit, rename, remove, *Remove this subscription* and *Review Windows proxy…*. Pasted and imported profiles are saved as managed copies after the bundled core accepted them. Subscription entries are checked when used, so one bad entry does not block the rest. The profile list can be changed only while disconnected, except for updating subscriptions.
- **Connect** = restore any pending proxy record, validate the run copy, make sure it has an anonymous loopback HTTP listener (adding or moving listeners in the run copy only, never in the profile file), start Xray, verify that Xray owns the listener, make one HTTPS request through it, and only then acquire the Windows proxy. Any failure undoes everything started and shows a plain-language problem; Windows is untouched unless the proxy transaction itself succeeded. A pre-existing external proxy or PAC requires one confirmation. Profiles with warnings (for example a listener reachable from the network) require one confirmation. **Disconnect** restores the proxy first, then stops Xray; if restoration cannot be verified the connection stays up and the user chooses to retry or disconnect anyway. **Switching** to another profile is a disconnect followed by a connect; in between, Windows uses its normal settings.
- **Health.** While connected, one HTTPS request through the tunnel every 20 seconds; two consecutive failures show *Connection problem* and a tray notification, recovery returns to *Connected*. A dead server is never disconnected automatically. An unexpected Xray exit restores the proxy; if the connection had worked for at least a minute the app connects the same profile once more, otherwise it reports the exit with Xray's own reason.
- **Fastest server.** Each profile runs in its own short-lived Xray with one private listener and no other inbound, five at a time, and must answer the saved HTTPS test address within 10 seconds. The fastest becomes the selected profile. Windows settings are not touched.
- **Subscriptions.** Only `https://` addresses. Downloaded through the tunnel while connected, otherwise with the user's Windows proxy settings; at most 4 MiB, 30 seconds. The answer is a list of share links, plain or base64; entries for other protocols are counted and skipped. A server that keeps its name keeps its identity and selection. A failed download leaves the previous servers in place.
- **Starting.** Opening the app starts nothing unless *Connect when the app opens* is on. *Start with Windows* opens it hidden in the notification area (`--background`); then a failed connect is retried up to three times, 15 seconds apart, because the network is often not ready at sign-in.
- **Closing.** Closing the window while connected hides it to the notification area (once-only notice); tray menu: open, connect/disconnect, exit. Exit, tray Exit, Windows logoff/shutdown and Task Manager *End task* restore the proxy first. Launching a second copy shows the running window, or says that it runs in another Windows session. Tray icon colour reflects state.
- **Crash safety.** After acquiring the proxy the app starts a guard (`XrayDesktop.exe --guard <pid> <journal-id>`) that waits for the GUI process and restores the journaled settings if the GUI dies without doing so. It acts only on its own journal, never overrides settings changed by someone else, and is ended when the proxy is restored. Startup recovery remains the fallback.
- **Editor dialog**: plain multiline monospace text. Saving asks Xray first; a rejected text is saved only if the user confirms. Line endings, BOM and unedited bytes are preserved. Formatting accepts only strict JSON, so comments are never lost.
- **Diagnostics tab**: run a group or everything, cancel, report preview; rows with outcome, elapsed time and details. Its saved HTTPS address is also the connect, health and speed-test target; text that is typed but not saved is not. **Settings**: startup and window preferences, saved as they change; reset; remove all profiles.

## 5. Architecture and repository

One GUI process, one owned Xray process per connection, a small guard process while the proxy is set, no services, and no IPC except a named mutex and event. One command gate in the main window serializes lifecycle transitions; use ordinary classes and a few test seams for OS effects. Separate pure logic from Win32 interop; no dependency injection framework, ORM, webview, or visual-designer generated code.

```text
src/XrayDesktop/
  Program.cs, Bootstrap.cs    # command line and startup
  App/                        # connection, session, run plan, server test, subscriptions
  Config/                     # profiles, share links, inspection, run-copy changes, snapshots
  Core/                       # xray.exe commands, output, owned process, job object
  Windows/                    # proxy transaction, journal, guard, autostart, single instance, TCP owner
  Diagnostics/                # probes, report
  Storage/                    # atomic files, bounded log
  UI/                         # MainForm (split by concern), dialogs, status text
tests/XrayDesktop.Checks/     # no-framework console test runner
scripts/                      # packaging and integration smoke tests
```

| Component | Responsibility / boundary |
|---|---|
| SessionController | Owns the Xray child process, its snapshot and log; start/stop/validate |
| ConnectionController | The user-visible connection: ordered connect/disconnect with undo, proxy acquire/release, health state |
| ShareLink / RunPlan | Share links to complete configurations; run-copy listener preparation |
| ServerTester / SubscriptionClient | Speed test of every profile; bounded download of server lists |
| StatusView | The words on the main screen, derived from connection and proxy state |
| ProxyGuard | Restores the journaled proxy when the GUI process dies |
| XrayProcess | Version/validation/start/stop, argument list, stdout/stderr, process ownership |
| ConfigInspector | Best-effort read-only inspection of inbounds/endpoints; no protocol schema enforcement |
| ProfileStore | The profile list, managed copies and subscriptions; every change is all-or-nothing |
| RunSnapshot | The exact bytes validated and run; removed afterwards |
| SystemProxy | Query/apply/refresh/verify current-user LAN proxy using WinINet; no network requests |
| ProxyRecovery | Durable snapshot and transaction journal; conflict-safe restoration |
| DiagnosticRunner | Cancellable, bounded network/local probes; independent clients for direct/proxy |
| LogBuffer / DiagnosticReport | Bounded session log; allowlisted export |
| UI | Render state, send commands; no direct registry writes or process starts |

Async I/O and process waits never block UI. Marshal events onto the UI thread; batch log updates. Commands never overlap each other or the background polls, and are cancellable. The proxy transaction has its own lock, because Windows shutdown restores it while a command may still run. Failures are worded for the user where they are raised. Dispose clients, process handles, streams and cancellation sources deterministically.

## 6. Configuration contract

1. A configuration is one complete `.json` or `.jsonc` file. Unknown keys survive unchanged. Inspection is best effort and allows comments and trailing commas; Xray is the final authority. Duplicate or ambiguous inbound keys cause a warning rather than guessing.
2. Import creates a managed copy; the source file is never edited or deleted. Profile IDs, not names, form file names. Profiles that reference an external file (from earlier versions) still load, and removing them never deletes that file.
3. When starting, the exact bytes go into a unique, private runtime snapshot, are hashed, validated and run. The working directory is the folder a file was imported from, so its relative paths resolve, or the app folder when that no longer exists. `XRAY_LOCATION_ASSET` points to the app folder; every other `XRAY_*` / `xray.*` variable is removed from the child environment. No shell or user-supplied arguments.
4. Snapshots are deleted when their run ends. Those left by a crash are deleted at the next start, while the single-instance lock is held. No copying of config into logs or report. Profiles, snapshots and subscription addresses are plaintext (Xray needs to read them); keep the folder private.
5. A successful validation means Xray can load the configuration, not that it has bound ports or connected to a server.
6. Configurations made from share links route private addresses directly and everything else through the server, with `domainStrategy: AsIs`: names are never resolved locally to choose a route, which would reveal them and trust forged answers. Certificate checks are never disabled; pinned certificates (`pcs`, `vcn`) are kept. Transports Xray removed (h2, quic) and Shadowsocks plugins are refused with an explanation.

### 6.1 Core commands (target version)

```text
xray.exe version
xray.exe run -test -format json -c <absolute snapshot path>
xray.exe run -format json -c <absolute snapshot path>
```

Use `ProcessStartInfo.ArgumentList`, absolute executable path, `UseShellExecute=false`, redirected stdout/stderr, no console window. Do not use `cmd.exe` or shell quoting. A timeout is an explicit failed/unknown check, not a successful validation. Do not execute untrusted binaries/configs: a config can access files, open listeners, or use other core features; GUI is not a sandbox. Warn about TUN, non-loopback listeners and potentially privileged or script-related features; TUN configurations are not supported by this controller.

### 6.2 Inbound discovery and endpoint policy

- Read `inbounds[].tag`, `protocol`, `listen`, `port`, relevant authentication options. Candidates: HTTP and SOCKS. Xray's SOCKS inbound can also accept HTTP in supported modes; verify behavior on v26.11.9, never assume it solely from protocol name. HTTP and SOCKS capabilities are independently tested.
- Only explicit loopback `127.0.0.1` / `::1` with a single port 1–65535 is eligible. Wildcard, omitted or non-loopback listeners warn about exposure. Listeners that require a login (`users`, `accounts`, `auth`) are left alone and never used by the app. `mixed` is Xray's SOCKS inbound under another name.
- Before starting, listeners whose port is in use or reserved by Windows move to a free port in the run copy. Without an anonymous HTTP listener, one is added. Other processes are never stopped.
- After starting, the listener must belong to the owned process according to the Windows TCP owner table within 10 seconds. If Xray ends instead, its own reason is shown.

## 7. Core lifecycle and state machine

Core states: `Missing`, `Checking`, `Stopped`, `Validating`, `Starting`, `Running`, `Stopping`, `Faulted`. Proxy states: `Unavailable`, `Unmanaged`, `External`, `Managed`, `RecoveryRequired`, `Conflict`, `UnreadableRecord`. The connection state combines them for the user, but "Connected" says that Windows apps use the profile only while the proxy state is `Managed`.

Startup: acquire the per-user mutex (all copies and sessions), reconcile the recovery journal, remove stale snapshots, load preferences and profiles, check the adjacent binary. A missing core does not block editing or recovery. An existing external proxy is not changed.

Child ownership: keep process handle/PID plus start time; use Windows Job Object with `KILL_ON_JOB_CLOSE` and non-inheritable job handle for validation and running core where applicable. Prefer a race-free creation/assignment strategy if available; otherwise assign promptly, document/test the narrow pre-assignment crash window, and refuse managed launch if assignment fails. Never use process name alone to kill. Graceful stop via supported Windows mechanism only if verified; otherwise bounded termination of owned child/job. Do not advertise graceful shutdown until tested. Wait for stdout/stderr drain without deadlock; cap output. Core may write configured log files separately; GUI cannot promise capture of those logs.

## 8. Windows proxy management (critical subsystem)

Scope: current user's default LAN/Internet Options proxy, not machine-wide WinHTTP, VPN/RAS per-connection settings, browsers with custom configuration, DNS/UDP or system-wide network capture. Use Unicode WinINet `InternetQueryOption` / `InternetSetOption` with `INTERNET_OPTION_PER_CONNECTION_OPTION`; query flags, proxy server, bypass list, auto-config URL (and supported relevant flags). Use `INTERNET_OPTION_SETTINGS_CHANGED` and `INTERNET_OPTION_REFRESH`, check API return values, and read back settings. Do not edit binary connection blobs or set `netsh winhttp` values. Fail closed on policy-managed/unreadable settings or inability to capture/restore relevant state. Do not elevate to bypass policy.

### 8.1 Transaction

1. Verify owned, live, unauthenticated HTTP-capable loopback listener. Read current LAN options including PAC/WPAD/auto-detect flags. If a proxy/PAC already exists, show what will be temporarily replaced and require consent. If current state cannot be accurately captured, refuse acquisition.
2. Persist recovery journal atomically before touching Windows: schema version, user scope, transaction ID, UTC timestamp, previous values/flags, intended values, stage, endpoint, owner identity. Save with durable flush and atomic same-volume replace. Never overwrite an outstanding unresolved transaction. Restrict permissions. No plaintext config or secrets in journal; an existing PAC URL can be sensitive, so protect it and omit it from reports.
3. Apply manual HTTP proxy for HTTP/HTTPS (not a TLS proxy server), preserving or explicitly documenting bypass behavior; proposed default bypass `<local>` plus loopback as supported. Temporarily disable conflicting PAC/auto-detect, preserve their values for exact restore. Verify read-back and refresh. Mark acquired only after success. If partially applied, attempt safe rollback and keep journal if ambiguous.
4. On disable/stop/exit/child exit, query current state. If it matches our applied state, restore original flags/server/bypass/PAC and verify. If another app/user changed anything, do not blindly overwrite; show current/original/applied differences and require explicit decision. For partial writes, recover only when observed state can be attributed safely to the transaction; otherwise require review. Keep unresolved journal and status prominent. Clear journal only after verified restoration or explicit user decision to retain external settings.
5. On next launch, reconcile unfinished journal before new core/proxy operation, even if core missing or folder moved. If state already equals original, clear journal; if exact intended state remains, restore; otherwise present conflict. Do not touch an unowned stale proxy merely because it uses localhost. Provide a manual Windows Settings recovery guide in app/README.

**Unreadable record:** if the journal cannot be read (for example after an administrator reset the Windows password), nothing is written. The user can check the proxy in Windows Settings and then have the record set aside; it is renamed, not deleted.

**Known limits:** a proxy transaction is not an OS-atomic compare-and-swap, so an outside writer can still race it; every step re-reads and treats surprises as conflicts. If the GUI and its guard are both killed, or the PC loses power, Windows may point at a dead listener until the next launch. The job object is assigned just after process creation, which leaves a very short window in which a crash could orphan Xray. Policy detection covers the known registry locations only.

## 9. Diagnostics and logging

All probes report `Pass / Fail / Warning / Skipped / Cancelled`, timestamp, elapsed ms, path, sanitized detail. Defaults are proposed and configurable: 5 s DNS/TCP, 10 s HTTP, 15 s config validation, 10 s listener readiness, 5 s version, 45 s overall suite; cap response bodies. Limit concurrency, never retry indefinitely. Run All is explicit; show destinations and warn direct tests reveal source IP and proxy tests follow config routing. Public IP test can be disabled. No credentials or real profile fixture in CI.

| ID | Probe | Implementation / interpretation |
|---|---|---|
| D01 | Core/version | File exists, process exit and version parsing |
| D02 | JSON inspection | Syntax/inspector compatibility; not substitute for core |
| D03 | Xray validation | Actual `run -test`; use same immutable snapshot |
| D04 | Remote endpoints | Best-effort known outbound server address/port extraction; unknown formats skipped, user can supply test endpoint; no blanket all-schema parsing |
| D05 | DNS | OS resolver for selected host (direct/local, not Xray DNS); IP literals skipped |
| D06 | TCP reachability | Direct bounded TCP handshake to chosen server address/port; not TLS, VLESS or UDP/QUIC validation |
| D07 | Local listener | Ports taken by other programs when disconnected; owned PID and TCP readiness when connected |
| D08 | HTTP proxy | Explicit HTTP proxy and HTTPS request with normal TLS verification; no direct fallback |
| D09 | SOCKS5 proxy | Explicit socks5 proxy; verify .NET handler behavior and no direct fallback in tests; authenticated inbounds unsupported in v1 |
| D10 | Direct internet | `SocketsHttpHandler.UseProxy=false`, HTTPS test; does not alter OS proxy; may bypass intended proxy, explicit consent |
| D11 | Proxied internet/latency | Same configurable HTTPS destination via chosen local proxy; report HTTP status and full request elapsed time, not network RTT |
| D12 | Public IP | Direct and proxied HTTPS requests to same configurable IP service, parse IP, show comparison; equal IP does not prove failure, different IP does not prove all traffic proxied |
| D13 | Windows proxy | Query flags/endpoint/bypass/PAC presence, compare with ownership journal; do not disclose sensitive URLs |
| D14 | Process health | Owned PID, uptime, exit code, last relevant errors; no automatic kill |

Proposed endpoints: `https://www.gstatic.com/generate_204` (expected 204) and `https://api.ipify.org` (IP result). Configurable, displayed before execution; no claim that services are reachable from all networks. For direct/proxy comparison use same endpoint, disable redirects by default, distinguish HTTP status, DNS, TLS and timeout; keep TLS certificate validation on. Use separate handlers and `WebProxy` with explicit URI; no implicit system proxy, environment proxy, bypass or direct fallback in explicit proxy probes. Validate via synthetic listener tests. SOCKS DNS behavior depends on handler/core; report what is measured, not unverified leak claims. A successful proxied request can still take a direct outbound selected by Xray routing. Skip dependent probes when prerequisites fail; allow independent tests while core is stopped. Network failures never alter configuration or switch routes automatically.

Logs: stdout and stderr are read as UTF-8 and kept in memory only, at most 5,000 lines or 2 million characters, with long lines cut. Copying or saving them requires a confirmation because they can contain addresses and secrets. Log files that a configuration itself requests are not collected.

Report export defaults to an allowlisted structured report: app/core versions, OS build, relevant state, diagnostic outcomes, durations, error categories. Omit raw configs, arbitrary log text, local filesystem paths, remote host/IP, public IP, PAC URLs, tokens, UUIDs, keys and usernames by default. No automatic upload.

## 10. Persistence and robustness

Every file carries a version and is written atomically (temporary file, flush, replace). `settings.json` holds the profiles, the selection and the subscriptions; `Subscriptions` and a profile's `SubscriptionId` are optional, so older lists load unchanged and older versions of the app ignore them. A list from a newer format is refused, not guessed at. A changed list is saved before the window shows it, new configurations are written before the list that names them, and removed ones are deleted last. An unreadable file is reported, defaults are used, and it is renamed rather than overwritten when the user starts a new one. Limits: configuration 10 MiB, list 1 MiB, 500 profiles. Failure to persist the proxy journal prevents acquisition.

## 11. Testing strategy and acceptance criteria

No third-party packages for runtime or tests: small deterministic console assertion runner with nonzero failure exit, plus PowerShell integration smoke tests on Windows. Fake proxy backend and fake process/clock where useful; synthetic Xray fixture uses loopback HTTP/SOCKS and `freedom` outbound to a local HTTP test server (no real remote server/credentials). Use dynamically selected test ports and handle races. Test actual core v26.11.9 on Windows. Do not modify a developer's real proxy settings in automated tests by default; native proxy tests are opt-in, isolated Windows VM/test account with cleanup in finally and external recovery instructions.

| Test | Release acceptance |
|---|---|
| A01 Missing core, wrong arch, version timeout | App opens, useful error, no proxy changes; editor/recovery usable |
| A02 Invalid JSON, invalid config, missing geodata | Core error surfaced, no proxy acquired, original bytes intact |
| A03 Profile editing and unknown keys | Explicit saves only; cancel/dirty handling; comments/Unicode/spaces and relative paths tested |
| A04 Dynamic HTTP/SOCKS endpoints | Correct detection; listener added or moved in the run copy; auth/nonlocal/ambiguous never used |
| A05 Port collision and unrelated Xray | No unrelated process killed or proxy directed to it; error shown |
| A06 Connect/disconnect races | Only one owned child/session; no blocked UI; stale callbacks ignored; bounded cancellation |
| A07 Connect and disconnect | A failed connect leaves the existing proxy untouched; valid acquisition and verified restore, repeat cycles |
| A08 Existing manual/PAC/WPAD settings | Consent and exact restore of captured semantics; policy/read/write/refresh failure visible |
| A09 Partial transaction and external mutation | Journal survives errors; no blind overwrite; recovery works from second portable copy |
| A10 Core killed while running | GUI observes exit, restores owned proxy, reports error |
| A11 GUI force kill | Owned child exits where job assignment complete; next launch restores owned proxy; documented crash interval |
| A12 Real local diagnostics | Direct versus proxy path proved by fake listener/counters; unreachable proxy never falls back direct; cancellation, TLS and HTTP errors visible |
| A13 Export security | Fixtures with UUID/key/token/URL/path/IP never appear in default report; optional raw requires warning |
| A14 Packaged EXE | Launch on clean Windows 11 x64 without installed .NET SDK/runtime, non-admin; locate adjacent core and assets; paths with spaces/Unicode |
| A15 Real VLESS config | User-provided private config validates, connects, browser uses Windows proxy when enabled, restore verified; no config in GitHub |
| A16 GUI/tray/DPI | Responsive during validation/log flood/diagnostics, keyboard navigation, 100/150/200% DPI, exit semantics |
| A17 Windows 10 | Representative supported edition tested before claiming compatibility |

Separate automated results from manual acceptance; record actual OS build, core version and test outcome. The checklist also covers link types, sign-out, the notification area, a failing server, subscriptions, the speed test, switching and autostart (A18–A25). A green CI run alone does not satisfy A08–A11, A14–A25 unless those exact scenarios were actually exercised. Do not declare stable with unresolved critical proxy/process defects. If a manual check cannot be performed, label build preview and document it.

## 12. Build, packaging and release pipeline

One GitHub Actions workflow initially; Windows hosted runner pinned to a concrete supported image (e.g. `windows-2025`, verify availability), .NET SDK pinned to a specific available 10.0 servicing version via `global.json` at implementation, action versions/commit SHAs pinned after verification. No floating core releases, no cache initially, no matrices, no installer/signing workflow. Permissions read-only for CI; release publishing separate and explicit. PRs and pushes run the same checks, plus manual dispatch.

1. Checkout; set up SDK; print `dotnet --info`; restore solution for the declared runtime/target; use lock files/locked mode after initial lock generation if needed. No third-party package restore beyond SDK/runtime packs.
2. Build Release with no restore; nullable and analyzers enabled; treat warnings as errors for owned code after baseline established. Run the console test harness with explicit project and nonzero failure propagation.
3. Obtain the pinned core from the official GitHub release, verify the asset checksum and individual payload hashes, extract to CI temp, confirm its version, and use the same verified bytes for both integration tests and packaging. No public endpoint dependency for functional CI. Fail clearly if the asset is unavailable; do not silently skip required integration checks, download twice, or replace with latest.
4. Publish GUI with `dotnet publish src/XrayDesktop/XrayDesktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:PublishTrimmed=false -p:DebugType=None -p:DebugSymbols=false -o <staging>` (restore/publish properties must match; confirm actual outputs). Do not rely on cross-compilation as proof of runtime behavior.
5. Assert the staged EXE and verified core files exist; run `--self-test` or `--version` headless paths that exit without changing proxy; fail on nonzero or timeout. Package only expected files, verify ZIP contents, payload hashes, internal manifest and the extracted GUI/core, compute SHA-256, upload artifact and build/test summaries. Test GUI behavior separately on real desktop. Never upload test logs containing secrets, private config or build caches, and never add unverified core files.
6. Release only after manual gate: tag the version, attach the verified portable ZIP and checksums plus known limitations. User downloads and unzips; no C# tools required.

## 13. Risks and decisions

| Risk / decision | Mitigation / status |
|---|---|
| Native WinINet marshaling or policy | Isolate wrapper, Unicode structs, correct buffer freeing, API error codes, fake backend + real VM tests |
| GUI hard crash leaves proxy enabled | Guard process restores within seconds; persistent journal and next-launch recovery as fallback |
| Process orphan before job assignment | Prefer atomic assignment, test ownership and failure; narrow race if standard process launch used |
| External proxy writer races | Re-read, journal and conservative conflict handling; no blind restore |
| Core evolution | Pinned v26.11.9 integration; warn other versions, delegate semantic validation to core |
| Real routing differs from intended VLESS | Probes report actual path used by app and observed IP, not guarantee of upstream or whole-machine tunnel |
| User config secrets | Local plaintext warning, ACL where supported, no telemetry, allowlisted export, never upload config |
| Windows 10 / signing | Verify supported editions; unsigned SmartScreen warning; no certification yet |
| Public probes blocked | User-selected URLs, explicit timeouts, distinguish test endpoint failure from core failure |

## 14. Primary references

Checked 2026-11-24. References establish available APIs/CLI, not proof of this application's implementation.

- Xray v26.11.9: https://github.com/XTLS/Xray-core/releases/tag/v26.11.9
- Xray tagged CLI source: https://github.com/XTLS/Xray-core/blob/v26.11.9/main/run.go
- Xray inbound docs: https://xtls.github.io/en/config/inbound.html
- Xray SOCKS inbound: https://xtls.github.io/en/config/inbounds/socks.html
- Xray HTTP inbound: https://xtls.github.io/en/config/inbounds/http.html
- WinINet options: https://learn.microsoft.com/en-us/windows/win32/wininet/setting-and-retrieving-internet-options
- WinINet flags: https://learn.microsoft.com/en-us/windows/win32/wininet/option-flags
- Windows Job Objects: https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects
- .NET single-file deployment: https://learn.microsoft.com/en-us/dotnet/core/deploying/single-file/overview
- .NET Windows support: https://learn.microsoft.com/en-us/dotnet/core/install/windows
- GitHub Actions .NET: https://docs.github.com/en/actions/tutorials/build-and-test-code/net
- GitHub Actions artifacts: https://docs.github.com/en/actions/tutorials/store-and-share-data
