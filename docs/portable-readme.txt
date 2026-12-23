Xray Desktop
============

For Windows x64. Extract the whole ZIP to a folder you own, such as Documents,
and run XrayDesktop.exe. The official Xray-core v26.11.9 is included. Nothing
else has to be installed and no administrator rights are needed. The program is
not signed, so Windows SmartScreen may warn.

GETTING STARTED
1. Copy a vless://, vmess://, trojan:// or ss:// link, or your provider's
   https:// subscription address. Choose Add > Paste link from clipboard.
   You can also import a .json file or drop one on the window.
2. Click Connect. The app starts Xray, tests the server with one request, and
   only then sets the Windows proxy. If the test fails, Windows is not touched
   and the window says what went wrong.
3. Click Disconnect when you are done. Your previous Windows proxy settings are
   put back exactly as they were.

GOOD TO KNOW
- More > Find the fastest server tests every profile and selects the quickest.
- More > Update subscriptions downloads your server lists again. Edits you made
  to a subscription's profile are replaced.
- While connected, choose another profile and click "Switch to".
- Settings has "Start with Windows" and "Connect when the app opens".
- Closing the window while connected keeps the connection running in the
  notification area. Use the icon there to disconnect or exit.
- If the server stops answering, the status becomes "Connection problem".
- Programs that ignore the Windows proxy settings do not use the connection.
  This is not a VPN.

Profiles made from links with version 0.4.0 or earlier looked up site names on
your own network. Remove them and paste the links again to correct that.

IF THE INTERNET STOPS WORKING
Start the app again; it restores your settings first. If a yellow notice
appears, choose "Restore my previous settings" or "Review". If that does not
help, open Windows Settings > Network & internet > Proxy and set your proxy by
hand. The encrypted record of your original settings is
%LOCALAPPDATA%\XrayDesktop\ProxyRecovery\pending.dpapi; keep it until your
settings are right.

WHAT THE APP SENDS
Connecting sends one HTTPS request through your server to
https://www.gstatic.com/generate_204, repeated every 20 seconds while connected.
You can change the address on the Diagnostics tab. Finding the fastest server
sends one through every profile. Subscriptions are downloaded only when you add
or update them. Diagnostics run only when you start them; tests that go around
the server show your own address and need your consent. There is no telemetry.

PRIVACY
Profiles, subscription addresses and logs contain access keys. They are stored
as plain text in the data folder next to the app, so keep it private. The
exported diagnostic report leaves out addresses, configurations and logs.

SHORTCUTS
F6 connect or disconnect, Ctrl+V paste link, Ctrl+O import, Ctrl+E edit,
Ctrl+L logs, Ctrl+D diagnostics, Ctrl+, settings, Ctrl+F find in logs.

REMOVING THE APP
Disconnect, turn off "Start with Windows", exit, and delete the folder.

examples/direct-test.json only tests the app: it connects directly and hides
nothing. SHA256SUMS.txt lists the checksums of these files. Licenses are in
THIRD-PARTY-NOTICES.txt and licenses/. You may replace xray.exe or the geodata
with another version; the app warns when it was not tested with it.

Command line: --background (start hidden), --version, --self-test, --help.
