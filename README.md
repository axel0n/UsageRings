# UsageRings

A small desktop widget that shows your Claude subscription usage (session / weekly limits) right on your wallpaper.
Inspired by the idea of [Usage4Claude](https://github.com/f-is-h/Usage4Claude), a macOS menu bar app. UsageRings is an independent project and not affiliated with it.

- Activity-style rings with a compact legend and reset times
- Sits on the desktop behind all windows, stays visible through Win+D, no taskbar or Alt+Tab entry
- Follows the Windows light/dark theme
- Right-click: refresh, open the usage page on claude.ai, refresh interval, lock position, start with Windows, quit
- Hover for plan and last update time

## Requirements

- Windows 10/11
- [Claude Code](https://claude.com/claude-code) signed in with a Claude Pro/Max/Team account.
  The widget reads Claude Code's login from `%USERPROFILE%\.claude\.credentials.json` (or `CLAUDE_CONFIG_DIR`), so there is no separate sign-in.
  It only reads the token and never refreshes or rewrites it. If the token expires because Claude Code hasn't been used for a while, the widget says so; open Claude Code once and it recovers.

## Install

Download `UsageRings.exe` from the [latest release](../../releases/latest) and run it. It's a single self-contained file; no .NET install needed.
Right-click the widget and enable **Start with Windows** to have it launch at sign-in.

Settings are stored in `%APPDATA%\UsageRings\settings.json`.

## Build from source

Requires the .NET 9 SDK.

```
dotnet publish -c Release -o dist                       # needs the .NET 9 runtime to run
dotnet publish -c Release -o release --self-contained -p:EnableCompressionInSingleFile=true   # standalone exe
```

## License

MIT, see [LICENSE](LICENSE).
