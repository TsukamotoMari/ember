using System.IO;
using System.Net.Http;
using Ember.Core;
using Microsoft.Web.WebView2.Core;

namespace Ember.Services;

/// <summary>
/// Network-level ad/tracker blocker. Uses the domain rules ("||host^") from EasyList, EasyPrivacy
/// and Peter Lowe's list, matched against every host suffix of each request. Same-site requests are
/// never blocked (approximated by eTLD+1), which keeps first-party sites from breaking.
/// Limits: no cosmetic (element-hiding) or path-based rules, so ads served from a site's own
/// domain (e.g. YouTube video ads) aren't blocked. Users who need that can load an extension.
/// </summary>
public sealed class AdBlocker
{
    private static readonly string[] Sources =
    [
        "https://easylist.to/easylist/easylist.txt",
        "https://easylist.to/easylist/easyprivacy.txt",
        "https://pgl.yoyo.org/adservers/serverlist.php?hostformat=adblockplus&showintro=0&mimetype=plaintext",
    ];

    private static readonly string[] Seed =
    [
        "doubleclick.net", "googlesyndication.com", "googleadservices.com", "adservice.google.com",
        "google-analytics.com", "googletagservices.com", "amazon-adsystem.com", "adnxs.com", "taboola.com",
        "outbrain.com", "criteo.com", "criteo.net", "scorecardresearch.com", "pubmatic.com", "rubiconproject.com",
        "openx.net", "moatads.com", "adsrvr.org", "quantserve.com", "hotjar.com", "media.net", "zedo.com",
    ];

    private static readonly TimeSpan MaxListAge = TimeSpan.FromDays(7);
    private readonly string _blockFile = Path.Combine(Paths.Data, "adblock-block.txt");
    private readonly string _allowFile = Path.Combine(Paths.Data, "adblock-allow.txt");

    // Swapped atomically when lists refresh; readers never see a half-built set.
    private volatile HashSet<string> _block;
    private volatile HashSet<string> _allow;

    public AdBlocker(bool enabled)
    {
        Enabled = enabled;
        _block = LoadSet(_blockFile, Seed);
        _allow = LoadSet(_allowFile, []);
    }

    public bool Enabled { get; set; }
    public int RuleCount => _block.Count;
    public long TotalBlocked { get; private set; }

    public void Attach(BrowserTab tab, CoreWebView2Environment env) =>
        Attach(tab.Core!, env, () => tab.Url, () => tab.BlockedCount++);

    /// <summary>
    /// Blocks ad/tracker requests in any WebView (tabs, sidebar apps). <paramref name="pageUrl"/> is the page
    /// requests are judged against (same-site requests are never blocked); <paramref name="onBlocked"/> runs per block.
    /// Call before the first navigation.
    /// </summary>
    public void Attach(CoreWebView2 core, CoreWebView2Environment env, Func<string?> pageUrl, Action? onBlocked = null)
    {
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All,
            CoreWebView2WebResourceRequestSourceKinds.All);
        core.WebResourceRequested += (_, e) =>
        {
            if (!Enabled) return;
            if (!Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return;

            Uri.TryCreate(pageUrl(), UriKind.Absolute, out var page);
            if (!IsBlocked(uri.Host, page?.Host)) return;

            e.Response = env.CreateWebResourceResponse(null, 403, "Blocked by Ember", "");
            onBlocked?.Invoke();
            TotalBlocked++;
        };
    }

    public bool IsBlocked(string host, string? pageHost)
    {
        if (pageHost != null && SiteOf(host) == SiteOf(pageHost)) return false;
        var block = _block.GetAlternateLookup<ReadOnlySpan<char>>();
        var allow = _allow.GetAlternateLookup<ReadOnlySpan<char>>();

        // Check "a.b.ads.com", "b.ads.com", "ads.com" without allocating substrings.
        var span = host.AsSpan();
        while (true)
        {
            if (allow.Contains(span)) return false;
            if (block.Contains(span)) return true;
            var dot = span.IndexOf('.');
            if (dot < 0 || span[(dot + 1)..].IndexOf('.') < 0) return false; // stop before bare TLD
            span = span[(dot + 1)..];
        }
    }

    /// <summary>Approximate registrable domain (eTLD+1). Handles common two-level suffixes like co.uk.</summary>
    private static string SiteOf(string host)
    {
        var parts = host.Split('.');
        if (parts.Length <= 2) return host;
        var secondLevelSuffix = parts[^1].Length == 2 && parts[^2].Length <= 3; // co.uk, com.au, ne.jp
        return secondLevelSuffix
            ? string.Join('.', parts[^3..])
            : parts[^2] + "." + parts[^1];
    }

    public async Task UpdateListsIfStaleAsync()
    {
        if (File.Exists(_blockFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(_blockFile) < MaxListAge) return;
        await UpdateListsAsync();
    }

    public async Task UpdateListsAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Ember/1.0");

        var block = new HashSet<string>(Seed, StringComparer.Ordinal);
        var allow = new HashSet<string>(StringComparer.Ordinal);
        var anySucceeded = false;
        foreach (var source in Sources)
        {
            try
            {
                var text = await http.GetStringAsync(source);
                await Task.Run(() => Parse(text, block, allow));
                anySucceeded = true;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Offline or list host down: keep whatever we already have.
            }
        }
        if (!anySucceeded) return;

        _block = block;
        _allow = allow;
        await File.WriteAllLinesAsync(_blockFile, block);
        await File.WriteAllLinesAsync(_allowFile, allow);
    }

    /// <summary>Extracts pure domain rules: "||host^" optionally followed by "$third-party"-style options.</summary>
    internal static void Parse(string text, HashSet<string> block, HashSet<string> allow)
    {
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            var target = block;
            if (line.StartsWith("@@"))
            {
                target = allow;
                line = line[2..];
            }
            if (!line.StartsWith("||")) continue;
            line = line[2..];

            var caret = line.IndexOf('^');
            if (caret <= 0) continue;
            var domain = line[..caret];
            var rest = line[(caret + 1)..];

            // Only accept rules that apply to the whole domain, not to specific pages or resource types.
            if (!rest.IsEmpty && !IsBroadOptions(rest)) continue;
            if (domain.IndexOfAny('/', '*', ':') >= 0 || domain.IndexOf('.') < 0) continue;

            target.Add(domain.ToString().ToLowerInvariant());
        }
    }

    private static bool IsBroadOptions(ReadOnlySpan<char> rest) =>
        rest.SequenceEqual("$third-party") || rest.SequenceEqual("$3p") || rest.SequenceEqual("$important")
        || rest.SequenceEqual("$third-party,important") || rest.SequenceEqual("$important,third-party");

    private static HashSet<string> LoadSet(string file, IEnumerable<string> fallback) =>
        File.Exists(file)
            ? new HashSet<string>(File.ReadLines(file), StringComparer.Ordinal)
            : new HashSet<string>(fallback, StringComparer.Ordinal);
}
