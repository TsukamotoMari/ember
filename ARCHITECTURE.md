# Ember architecture

Windows-only browser: **.NET 10 WPF + WebView2** (Chromium via the shared Edge WebView2 runtime).

```
src/Ember/
  Core/        tab model + lifecycle (BrowserTab, TabManager), settings, storage, IBrowserHost   [owner: Mira]
  Services/    history, bookmarks, ad blocker                                                    [owner: Mira]
  Gx/          GX Control: ResourceMonitor, CPU (job object), network (CDP), RAM limiter          [owner: Mira]
  UI/          MainWindow shell, GX/History/Bookmarks panels                                     [owner: Mira]
  Features/    sidebar apps, theming, sounds, new tab page bridge, AI assistant, settings UI     [owner: Kai]
  Assets/NewTab/  new tab page (served at https://ember.newtab/)                                 [owner: Kai]
  Themes/Theme.xaml  shared brushes + control styles                                             [shared: append-only]
```

## Process and window model
- `App` owns startup: `SingleInstance.TryAcquire` (a per-user mutex keyed on the data folder + a current-user-only
  named pipe; a second launch forwards its arguments and exits) → `BrowserCore.Initialize()` → windows.
- `BrowserCore` holds what all windows share: the WebView2 environment, CPU limiter, history, bookmarks, ad blocker.
  `Initialize()` must run before WebView2 starts so its processes inherit the CPU job object.
- Any number of `MainWindow`s; the app exits when the last one closes. A window is normal or private
  (`IBrowserHost.IsPrivate`); private windows use InPrivate controllers and must not write history or session.
- `SessionStore` (Core) owns session.json: every regular window registers as an `ISessionWindow` and calls
  `MarkDirty()` on tab/URL/pin/bounds changes (2 s debounce). `WindowClosing` drops a window unless it's the last;
  `Freeze()` (logoff, crash loop) saves all windows and ignores the teardown that follows.
- `Paths.Root` is `%LOCALAPPDATA%\Ember`, or `EMBER_HOME` when set (tests and side-by-side test runs).
- Unhandled UI exceptions are logged (`Core/Log.cs`) and shown; 5 within a minute closes the app cleanly.

## Tab groups
- `TabGroup` (Core) + `BrowserTab.Group`. Change membership only through `TabManager` (CreateGroup, AddToGroup,
  RemoveFromGroup, Ungroup, CloseGroup, MoveTab); `TabGroup.Normalize` enforces the invariants after every change:
  pinned tabs are ungrouped and a group's tabs are contiguous. Display flags (`IsGroupStart`, `IsInCollapsedGroup`) come from it.
- Activating a tab expands its group; collapsing the active tab's group activates the nearest visible tab.

## Seams between shell and features
- `Features/FeatureRegistry.cs` is the **only** call site from the shell into features:
  `Initialize(host)` (runs once per window; app-wide setup must be idempotent), `GetSidebarItems(host)`,
  `OnTabCreated(host, tab)`, `OpenSettings(host, page)`.
- `IBrowserHost` (Core/IBrowserHost.cs) is what features use: environment, settings, tabs, history,
  bookmarks, ad blocker, `OpenTabAsync`, `NavigateActive`, `ToggleSidePanel`.
- Side panels: return `SidebarItem(id, glyph, tooltip, createPanel, width)`; implement
  `ISidePanelLifecycle` to suspend work when hidden.
- Settings: `EmberSettings` is `partial`; feature settings go in `Features/Settings/EmberSettings.Features.cs`.
- Theme: all colors are `DynamicResource Ember.*` brushes; replace them in `Application.Current.Resources` to re-theme.

## Invariants
- One shared `CoreWebView2Environment` (one browser process group, one profile under `Paths.Profile`).
- Background tabs are `Visibility.Hidden` (never Collapsed) so their HWND exists.
- A tab's `CoreWebView2` can be disposed by the RAM limiter at any time; never cache it, use `tab.Core`.
- WebView2 is an HWND: WPF content can't overlap it (airspace). Use a `Popup` for overlays.
- Never block the UI thread: `WebResourceRequested` runs on it for every request.
- Web messages from pages are untrusted: privileged bridges must check the sender origin.

## Build / run
```
dotnet build src/Ember
src/Ember/bin/Debug/net10.0-windows/Ember.exe [url]
dotnet publish src/Ember -c Release   # ReadyToRun, framework-dependent, win-x64
dotnet test tests/Ember.Tests         # xunit; a module initializer points EMBER_HOME at a temp folder
```
