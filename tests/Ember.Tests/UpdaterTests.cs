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

    [Fact]
    public void Parses_a_normal_release()
    {
        var info = Updater.ParseRelease(Release(), Repo);
        Assert.NotNull(info);
        Assert.Equal(new Version(1, 2, 3), info!.Version);
        Assert.Equal(Sha, info.Sha256);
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
        Assert.Null(Updater.ParseRelease(json, Repo));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2.0")]
    [InlineData("V2.0.1-beta", "2.0.1")]
    public void Parses_tags(string tag, string expected) => Assert.Equal(Version.Parse(expected), Updater.ParseVersion(tag));

    [Fact]
    public void Checks_at_most_daily()
    {
        var now = new DateTime(2026, 12, 8, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(Updater.IsDue(null, now));
        Assert.False(Updater.IsDue(now.AddHours(-23), now));
        Assert.True(Updater.IsDue(now.AddHours(-25), now));
    }
}
