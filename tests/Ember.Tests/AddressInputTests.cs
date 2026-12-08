using Ember.Core;

namespace Ember.Tests;

public class AddressInputTests
{
    private const string Search = "https://search.test/?q={0}";

    [Theory]
    [InlineData("https://example.com", "https://example.com/")]
    [InlineData("example.com", "https://example.com/")]
    [InlineData("  example.com/path?x=1  ", "https://example.com/path?x=1")]
    [InlineData("localhost:3000", "http://localhost:3000/")]
    [InlineData("127.0.0.1:8080/api", "http://127.0.0.1:8080/api")]
    [InlineData("about:blank", "about:blank")]
    public void Urls_are_navigated(string input, string expected) =>
        Assert.Equal(expected, AddressInput.Resolve(input, Search));

    [Theory]
    [InlineData("best gaming mouse", "https://search.test/?q=best%20gaming%20mouse")]
    [InlineData("hello", "https://search.test/?q=hello")]
    [InlineData("javascript:alert(1)", "https://search.test/?q=javascript%3Aalert%281%29")]
    [InlineData("example.", "https://search.test/?q=example.")]
    public void Everything_else_is_searched(string input, string expected) =>
        Assert.Equal(expected, AddressInput.Resolve(input, Search));

    [Fact]
    public void Blank_input_returns_null() => Assert.Null(AddressInput.Resolve("   ", Search));
}
