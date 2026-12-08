# Ember

A fast, gamer-styled Windows browser built on Chromium (Microsoft Edge WebView2) and .NET 10 WPF.

## Features
- **Tabs and windows**: drag to reorder, middle-click to close, Ctrl+Shift+T to reopen. Ctrl+N opens another window.
  Session restore brings back every window with its tabs and position (restored tabs load lazily); the session is
  saved a couple of seconds after each change, so a crash or Windows restart doesn't lose it. Closing one of several
  windows drops it from the session; closing the last one keeps it.
  The strip scrolls (mouse wheel) when it's full. Right-click a tab to pin, mute, duplicate, bookmark or close others/to the right.
- **Tab groups**: right-click a tab > *Add tab to new group*. Click a group's chip to collapse/expand it; right-click it
  to rename, recolor, add a tab, ungroup or close the group. Drag tabs into or out of a group. Groups are saved with the session.
- **GX Cleaner** (Settings > Cleaner): shows cache size and clears cache, cookies, history, downloads and autofill.
- **GX Mods** (Settings > Mods): built-in presets (dark everything, hide YouTube Shorts/recommendations, stop animations)
  and your own CSS per site. **Video pop-out** button on videos opens picture-in-picture.
- **Private windows** (Ctrl+Shift+N or `Ember.exe --private`): InPrivate WebView2 session, nothing written to history or the saved session.
- **Single instance**: links opened from other apps land as a new tab in the running window.
- **Default browser**: Settings > General > *Make Ember my default browser* registers Ember (per user, no admin)
  and opens Windows' Default apps page, where Windows requires you to confirm.
- **Downloads panel** (Ctrl+J), **site permissions** (Settings > Site permissions) and a **panic button**
  (F9 by default: mutes every tab and minimizes, optionally switching to a safe page; Shift+F9 unmutes).
- **GX Control** (rail icon): live RAM/CPU readout, RAM limiter (sleeps then unloads background tabs),
  CPU limiter (Windows job-object hard cap), network limiter, idle tab sleeping, Hot Tabs Killer.
- **Ad & tracker blocker**: EasyList + EasyPrivacy + Peter Lowe domain rules, auto-refreshed weekly. Covers tabs and sidebar apps.
- **History, bookmarks, address-bar suggestions**, fullscreen video, downloads, print, dev tools.
- **Import** bookmarks (incl. Opera GX speed dials) and history from Opera GX, Opera, Edge, Chrome, Brave,
  Vivaldi and Firefox: menu > *Import from another browser...*. Works while the other browser is open.
  Open tabs can come along too, as unloaded tabs (up to 50; extras go to a bookmark folder) or as a bookmark folder.
  Chromium browsers lock their live session, so while one is running you get its previous session's tabs.
- Sidebar apps, themes, sounds, image or looping video wallpapers, gaming news/deals new tab page, Claude AI assistant,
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
| Ctrl+F | Find in page |
| Ctrl+N / Ctrl+Shift+N | New window / new private window |
| F9 | Panic button (configurable) |
| F11 | Full screen |
| Shift+Esc | Browser task manager |

## Requirements
- Windows 10/11 x64
- Microsoft Edge WebView2 Runtime (preinstalled on Windows 11)
- .NET 10 Desktop Runtime (to run) / .NET 10 SDK (to build)

## Install
Run `Ember-Setup.exe` (build it with `powershell -ExecutionPolicy Bypass -File tools/build-setup.ps1`; output in `dist/`).
It installs for your account only, no admin, to `%LOCALAPPDATA%\Programs\Ember`, adds a Start menu shortcut and an
*Apps & features* entry. Running a newer setup updates in place and keeps your data. Uninstall from *Apps & features*;
it asks before deleting browsing data. If the .NET 10 Desktop Runtime is missing, Windows offers to download it.

## Updates and releases
Installed copies check GitHub Releases (`InstallInfo.GitHubRepo`) once a day (Settings > General > *Update Ember
automatically*, or menu > *Check for updates*). A newer `Ember-Setup.exe` is downloaded, checked against the SHA-256
digest GitHub publishes for it, and an **Update** button appears; it restarts Ember into the new version with all
windows restored. Dev builds never update themselves.

To release, push a tag, e.g. `git tag v1.0.0 && git push origin v1.0.0`. `.github/workflows/release.yml` runs
the tests, builds the installer with that version and publishes the release. Tags with a label (`v1.0.0-alpha.2`)
become GitHub pre-releases: alpha/beta installs update to newer pre-releases and to the final release, while
stable installs only take stable releases.

## Build & run
```sh
dotnet build src/Ember
src/Ember/bin/Debug/net10.0-windows/Ember.exe            # optional: pass a URL
dotnet publish src/Ember -c Release -o publish          # optimized (ReadyToRun) build in ./publish
dotnet test tests/Ember.Tests                           # unit tests (use a throwaway data folder)
```
Set `EMBER_REGISTRY_TESTS=1` to also run the default-browser registry round-trip (writes and then removes HKCU keys).

User data lives in `%LOCALAPPDATA%\Ember` (`Profile` = cookies/cache/extensions, `Data` = settings, history, bookmarks,
`Logs` = daily logs kept 7 days; URLs are never logged). Set `EMBER_HOME` to use another folder (handy for testing;
each data folder gets its own single instance).

## Known limits
- Ad blocking is domain-level only: no cosmetic filtering, so first-party ads (e.g. YouTube video ads) aren't blocked.
  Load an MV3 blocker extension if you need that.
- The CPU cap includes Ember's own UI; the minimum is 10% of total CPU.
- The network limiter splits the budget evenly across awake tabs; out-of-process iframes aren't throttled.
- No built-in VPN or cross-device sync (both need server infrastructure).
- Import can't bring over saved passwords or cookies: WebView2 has no password-import API and Chromium
  encrypts both so only the owning browser can read them. Sign in once and Ember remembers you.

See [ARCHITECTURE.md](ARCHITECTURE.md) for how the pieces fit.
