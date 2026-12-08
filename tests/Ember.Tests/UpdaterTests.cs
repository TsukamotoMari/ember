using Ember.Services;

namespace Ember.Tests;

public class UpdaterTests
{
    private const string Repo = "owner/ember";
    private static readonly string Sha = new('a', 64);

    private static string Release(string tag = "v1.2.3", string? url = null, string? digest = "default", long size = 1_500_000,
        bool prerelease = false, string name = "Ember-Setup.exe")
    {
        url ??= $"https://github.com/{Repo}/releases/download/{tag}/Ember-Setup.exe";
        var digestJson = digest == null ? "" : $", \"digest\": \"{(digest == "default" ? "sha256:" + Sha : digest)}\"";
        return $$"""
            { "tag_name": "{{tag}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
              "assets": [ { "name": "notes.txt", "browser_download_url": "https://github.com/{{Repo}}/releases/download/x/notes.txt", "size": 5 },
                          { "name": "{{name}}", "browser_download_url": "{{url}}", "size": {{size}}{{digestJson}} } ] }
            """;
    }

    private static ReleaseInfo? Parse(string json, bool allowPrerelease = false)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        return Updater.ParseRelease(doc.RootElement.Clone(), Repo, allowPrerelease);
    }

    private static AppVersion V(string text) => Updater.ParseVersion(text)!;

    [Fact]
    public void Parses_a_normal_release()
    {
        var info = Parse(Release());
        Assert.NotNull(info);
        Assert.Equal(V("1.2.3"), info!.Version);
        Assert.Equal(Sha, info.Sha256);
    }

    [Fact]
    public void Prerelease_versions_order_below_their_release()
    {
        Assert.True(V("1.0.0") > V("1.0.0-alpha"));
        Assert.True(V("1.0.0-alpha.2") > V("1.0.0-alpha"));
        Assert.True(V("1.0.0-beta") > V("1.0.0-alpha.2"));
        Assert.True(V("1.0.1-alpha") > V("1.0.0"));
        Assert.Equal(0, V("v1.0.0-alpha+abc").CompareTo(V("1.0.0-alpha")));
    }

    [Fact]
    public void Stable_builds_skip_prereleases_but_alpha_builds_follow_them()
    {
        var list = $"[{Release(tag: "v1.0.0-alpha.2", prerelease: true)}, {Release(tag: "v0.9.0")}]";
        Assert.Equal(V("1.0.0-alpha.2"), Updater.SelectUpdate(list, Repo, V("1.0.0-alpha"))!.Version);
        Assert.Equal(V("0.9.0"), Updater.SelectUpdate(list, Repo, V("0.8.0"))!.Version);
        Assert.Null(Updater.SelectUpdate(list, Repo, V("0.9.0")));

        var withFinal = $"[{Release(tag: "v1.0.0")}, {Release(tag: "v1.0.0-alpha.2", prerelease: true)}]";
        Assert.Equal(V("1.0.0"), Updater.SelectUpdate(withFinal, Repo, V("1.0.0-alpha"))!.Version);
    }

    [Theory]
    [InlineData("missing-digest")]
    [InlineData("bad-digest")]
    [InlineData("other-repo")]
    [InlineData("prerelease")]
    [InlineData("no-installer")]
    [InlineData("too-big")]
    [InlineData("bad-tag")]
    public void Rejects_releases_it_cannot_trust(string variant)
    {
        var json = variant switch
        {
            "missing-digest" => Release(digest: null),
            "bad-digest" => Release(digest: "md5:abc"),
            "other-repo" => Release(url: "https://github.com/evil/ember/releases/download/v1.2.3/Ember-Setup.exe"),
            "prerelease" => Release(prerelease: true),
            "no-installer" => Release(name: "Ember-Portable.zip"),
            "too-big" => Release(size: 500L * 1024 * 1024),
            _ => Release(tag: "nightly"),
        };
        Assert.Null(Parse(json));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2.0.1-Beta", "2.0.1-beta")]
    [InlineData("1.0.0-alpha+abc123", "1.0.0-alpha")]
    public void Parses_tags(string tag, string expected) => Assert.Equal(expected, Updater.ParseVersion(tag)!.ToString());

    [Theory]
    [InlineData("nightly")]
    [InlineData("1.0.0-")]
    [InlineData("1.0.0-al pha")]
    public void Rejects_bad_tags(string tag) => Assert.Null(Updater.ParseVersion(tag));

    [Fact]
    public void Checks_at_most_daily()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(Updater.IsDue(null, now));
        Assert.False(Updater.IsDue(now.AddHours(-23), now));
        Assert.True(Updater.IsDue(now.AddHours(-25), now));
    }
}

/// <summary>Hits the real GitHub API, so it only runs with EMBER_NETWORK_TESTS=1.</summary>
public class UpdaterLiveTests
{
    [Fact]
    public async Task Real_release_list_yields_a_trusted_installer_for_an_older_alpha()
    {
        if (Environment.GetEnvironmentVariable("EMBER_NETWORK_TESTS") != "1") return;
        using var http = new System.Net.Http.HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Ember-Updater-Tests");
        var json = await http.GetStringAsync($"https://api.github.com/repos/{Ember.Core.InstallInfo.GitHubRepo}/releases?per_page=20");

        var update = Updater.SelectUpdate(json, Ember.Core.InstallInfo.GitHubRepo, Updater.ParseVersion("0.9.0-alpha")!);

        Assert.NotNull(update);
        Assert.Equal(64, update!.Sha256.Length);
        Assert.StartsWith($"https://github.com/{Ember.Core.InstallInfo.GitHubRepo}/releases/download/", update.DownloadUrl);
    }
}
