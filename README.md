# RoLite Account Manager

A lightweight, modern-looking fork of [ic3w0lf22/Roblox-Account-Manager](https://github.com/ic3w0lf22/Roblox-Account-Manager).
Rewritten from scratch in WPF / .NET 8: one ~1.4 MB `RoLite.exe`, no bundled Chromium, no Nexus, no web server.

## What it does

| | |
|---|---|
| **Accounts** | Add by signing in through an embedded Edge window (WebView2, throw-away profile) or by pasting `.ROBLOSECURITY` cookies (several at once). Avatars, alias, group, notes, cookie-expiry status. |
| **Launch** | Join a game by place ID or any game link, a specific server (Job ID or `gameInstanceId` link), a private server (`privateServerLinkCode=` or `roblox.com/share?code=…&type=Server` links), or follow a user. Each tab remembers its own text. Multi-select to launch several accounts with a configurable delay; the button turns into **Stop** mid-batch. |
| **Saved games** | The star next to the launch box keeps a named list of games and private servers; click one to fill it in. Stored in `settings.json` in the data folder, not encrypted. |
| **Multi-Roblox** | One toggle. Holds Roblox's singleton handles so several clients can run. Turn it on *before* opening Roblox. |
| **Organise** | Groups sidebar with counts, search (Ctrl+F), bulk group moves, move-to-top, live “clients running” count with *Close all*. |
| **Import** | Reads `AccountData.json` from the original manager (default encryption or plain; password-protected files must be un-passworded there first). |

## Security

- Cookies are stored only in `%APPDATA%\RoLite\accounts.dat`, encrypted with Windows DPAPI (current user). Drop an empty file named `portable` next to the exe to keep data beside it instead.
- Cookies are sent only to `*.roblox.com`. There is no local API server, no telemetry, no auto-updater.
- The app never shows or copies cookies. Anyone with a cookie controls the account: never paste one someone sends you.

## Build

Needs the .NET 8 SDK (builds on Windows, or Linux/macOS thanks to `EnableWindowsTargeting`):

```bash
dotnet publish src/RoLite/RoLite.csproj -c Release -r win-x64 -o out
```

`out/RoLite.exe` needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0). Add `--self-contained true` for a larger exe that needs nothing installed.
GitHub Actions builds both on every push (artifact **RoLite**) and attaches them to a release when you push a `v*` tag.

## Dropped from the original

Nexus/Lua control, the local web API, server browser, theme editor, account utilities (password/email/PIN changes, trading, etc.), FPS unlocker, auto-relaunch, window arranging. Open an issue (or ask) if you want one back.

## Known caveats

- Private-server joins rely on Roblox's page still exposing an access code; if it doesn't, RoLite falls back to launching with the link code only.
- Roblox can change its launch protocol or singleton names at any time; if launching or Multi-Roblox breaks after a Roblox update, that's the likely cause.
- Using multiple accounts may be against a particular game's rules. Use responsibly.

## License

GPL-3.0, same as the project it forks. See [LICENSE](LICENSE).
