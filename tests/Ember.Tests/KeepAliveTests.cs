using Ember.Core;

namespace Ember.Tests;

public class KeepAliveTests
{
    [Fact]
    public void Released_only_when_the_last_handle_is_disposed_and_double_dispose_is_harmless()
    {
        var tab = new BrowserTab();
        var released = 0;
        tab.KeepAliveReleased += _ => released++;

        var a = tab.KeepViewAlive();
        var b = tab.KeepViewAlive();
        Assert.True(tab.IsKeptAlive);

        a.Dispose();
        a.Dispose(); // must not release b's hold
        Assert.True(tab.IsKeptAlive);
        Assert.Equal(0, released);

        b.Dispose();
        Assert.False(tab.IsKeptAlive);
        Assert.Equal(1, released);

        b.Dispose();
        Assert.Equal(1, released);
    }
}
