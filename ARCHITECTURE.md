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

## Seams between shell and features
- `Features/FeatureRegistry.cs` is the **only** call site from the shell into features:
  `Initialize(host)`, `GetSidebarItems(host)`, `OnTabCreated(host, tab)`, `OpenSettings(host)`.
- `IBrowserHost` (Core/IBrowserHost.cs) is what features use: environment, settings, tabs, history,
  bookmarks, ad blocker, `OpenTabAsync`, `NavigateActive`, `ToggleSidePanel`.
- Side panels: return `SidebarItem(id, glyph, tooltip, createPanel, width)`; implement
  `ISidePanelLifecycle` to suspend work when hidden.
- Settings: `EmberSettings` is `partial`; feature settings go in `Features/Settings/EmberSettings.Features.cs`.
- Theme: all colors are `DynamicResource Ember.*` brushes; replace them in `Application.Current.Resources` to re-theme.

## Invariants
- One shared `CoreWebView2Environment` (one browser process group, one profile at %LOCALAPPDATA%\Ember\Profile).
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
```
