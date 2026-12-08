using Ember.Services;

namespace Ember.Tests;

public class AdBlockerTests
{
    [Fact]
    public void Parse_keeps_only_whole_domain_rules()
    {
        var block = new HashSet<string>();
        var allow = new HashSet<string>();
        AdBlocker.Parse("""
            ! comment
            ||ads.example.com^
            ||tracker.test^$third-party
            ||Upper.Case.Test^
            ||path.test/ads/*
            ||typed.test^$script
            ||domainlimited.test^$domain=foo.com
            @@||allowed.ads.example.com^
            example.com##.banner
            """, block, allow);

        Assert.Equal(["ads.example.com", "tracker.test", "upper.case.test"], block.Order());
        Assert.Equal(["allowed.ads.example.com"], allow);
    }

    [Theory]
    [InlineData("doubleclick.net", "news.test", true)]
    [InlineData("stats.g.doubleclick.net", "news.test", true)]   // subdomain of a blocked domain
    [InlineData("notdoubleclick.net", "news.test", false)]       // suffix match is per label, not substring
    [InlineData("doubleclick.net", "www.doubleclick.net", false)] // first-party is never blocked
    [InlineData("cdn.example.org", "news.test", false)]
    public void IsBlocked_matches_host_suffixes(string host, string page, bool blocked) =>
        Assert.Equal(blocked, new AdBlocker(enabled: true).IsBlocked(host, page));
}
