# Ember

A fast, gamer-styled Windows browser built on Chromium (Microsoft Edge WebView2) and .NET 10 WPF.

## Features
- **Tabs**: drag to reorder, middle-click to close, Ctrl+Shift+T to reopen, session restore (restored tabs load lazily).
- **GX Control** (rail icon): live RAM/CPU readout, RAM limiter (sleeps then unloads background tabs),
  CPU limiter (Windows job-object hard cap), network limiter, idle tab sleeping, Hot Tabs Killer.
- **Ad & tracker blocker**: EasyList + EasyPrivacy + Peter Lowe domain rules, auto-refreshed weekly.
- **History, bookmarks, address-bar suggestions**, fullscreen video, downloads, print, dev tools.
- **Import** bookmarks (incl. Opera GX speed dials) and history from Opera GX, Opera, Edge, Chrome, Brave,
  Vivaldi and Firefox: menu > *Import from another browser...*. Works while the other browser is open.
  Open tabs can come along too, as unloaded tabs (up to 50; extras go to a bookmark folder) or as a bookmark folder.
  Chromium browsers lock their live session, so while one is running you get its previous session's tabs.
- Sidebar apps, themes, sounds, wallpapers, gaming news/deals new tab page, Claude AI assistant,
  Chrome extensions (load unpacked): see `src/Ember/Features`.

## Keyboard shortcuts
| Keys | Action |
|---|---|
| Ctrl+T / Ctrl+W | New / close tab |
| Ctrl+Shift+T | Reopen closed tab |
| Ctrl+Tab, Ctrl+Shift+Tab, Ctrl+1..9 | Switch tabs |
| Ctrl+L, F6 | Focus address bar (Alt+Enter opens in new tab) |
| F5 / Ctrl+F5 | Reload / hard reload |
| Alt+Left / Alt+Right | Back / forward |
| Ctrl+D, Ctrl+H, Ctrl+Shift+O, Ctrl+J | Bookmark, history, bookmarks, downloads |
| F11 | Full screen |
| Shift+Esc | Browser task manager |

## Requirements
- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime (preinstalled on Windows 11)
- .NET 10 Desktop Runtime (to run) / .NET 10 SDK (to build)

## Build & run
```sh
dotnet build src/Ember
src/Ember/bin/Debug/net10.0-windows/Ember.exe            # optional: pass a URL
dotnet publish src/Ember -c Release -o publish          # optimized (ReadyToRun) build in ./publish
```

User data lives in `%LOCALAPPDATA%\Ember` (`Profile` = cookies/cache/extensions, `Data` = settings, history, bookmarks).

## Known limits
- Ad blocking is domain-level only: no cosmetic filtering, so first-party ads (e.g. YouTube video ads) aren't blocked.
  Load an MV3 blocker extension if you need that.
- The CPU cap includes Ember's own UI; the minimum is 10% of total CPU.
- The network limiter splits the budget evenly across awake tabs; out-of-process iframes aren't throttled.
- No built-in VPN or cross-device sync (both need server infrastructure).
- Import can't bring over saved passwords or cookies: WebView2 has no password-import API and Chromium
  encrypts both so only the owning browser can read them. Sign in once and Ember remembers you.

See [ARCHITECTURE.md](ARCHITECTURE.md) for how the pieces fit.
