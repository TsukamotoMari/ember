using System.Text.RegularExpressions;
using Ember.Features.Mods;

namespace Ember.Tests;

public class ModsTests
{
    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("  https://WWW.Example.com:8080/path?q=1 ", "example.com")]
    [InlineData("*.example.com", "*.example.com")]
    [InlineData("localhost", "localhost")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    [InlineData("*", "*")]
    public void Normalize_AcceptsWhatPeoplePaste(string input, string expected) =>
        Assert.Equal(expected, HostPattern.Normalize(input));

    [Theory]
    [InlineData("")]
    [InlineData("exa mple.com")]
    [InlineData("a..b")]
    [InlineData("*example.com")]
    [InlineData("foo.*")]
    [InlineData("(.*)")]
    public void Normalize_RejectsNonHosts(string input) => Assert.Null(HostPattern.Normalize(input));

    [Theory]
    [InlineData("youtube.com", "youtube.com", true)]
    [InlineData("www.youtube.com", "youtube.com", true)]
    [InlineData("m.youtube.com", "youtube.com", true)]
    [InlineData("notyoutube.com", "youtube.com", false)]
    [InlineData("youtube.com.evil.test", "youtube.com", false)]
    [InlineData("youtubeXcom", "youtube.com", false)]
    [InlineData("a.example.com", "*.example.com", true)]
    [InlineData("example.com", "*.example.com", false)]
    [InlineData("anything.test", "*", true)]
    public void Matches_CoversSubdomainsButNotLookalikes(string host, string pattern, bool expected) =>
        Assert.Equal(expected, HostPattern.Matches(host, [pattern]));

    [Fact]
    public void NoPatterns_MatchesEverySite() => Assert.True(HostPattern.Matches("anything.test", []));

    [Fact]
    public void ParseList_SplitsDeduplicatesAndReportsBadEntries()
    {
        var good = HostPattern.ParseList("a.com, www.a.com\nb.org;  !!", out var rejected);
        Assert.Equal(["a.com", "b.org"], good);
        Assert.Equal(["!!"], rejected);
    }

    [Fact]
    public void Script_IsNullWhenNothingIsEnabled() =>
        Assert.Null(ModScript.Build([], [new UserMod { Enabled = false, Css = "a{}" }, new UserMod { Css = "  " }]));

    [Fact]
    public void Script_EmbedsCssAsAnEscapedString()
    {
        var script = ModScript.Build([], [new UserMod { Css = "a::after { content: \"</script>`${x}\" }" }])!;
        Assert.DoesNotContain("</script>", script);
        Assert.DoesNotContain("\"</", script);
    }

    [Fact]
    public void Presets_HaveUniqueIdsAndValidSites()
    {
        Assert.Equal(ModCatalog.Presets.Count, ModCatalog.Presets.Select(p => p.Id).Distinct().Count());
        foreach (var site in ModCatalog.Presets.SelectMany(p => p.Sites)) Assert.Equal(site, HostPattern.Normalize(site));
        Assert.All(ModCatalog.Presets, p => _ = new Regex(HostPattern.ToRegex(p.Sites)));
    }
}
