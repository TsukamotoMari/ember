using System.IO;
using Ember.Core;

namespace Ember.Tests;

public class SessionStoreTests
{
#pragma warning disable CS0618 // exercising the legacy fields on purpose
    [Fact]
    public void Migrate_turns_the_legacy_tab_list_into_one_window()
    {
        var settings = new EmberSettings { SavedTabs = ["https://a.test/", "https://b.test/"], SavedPinnedCount = 1 };
        var window = Assert.Single(SessionStore.Migrate(settings));
        Assert.Equal(["https://a.test/", "https://b.test/"], window.Tabs);
        Assert.Equal(1, window.PinnedCount);
    }

    [Fact]
    public void Migrate_handles_missing_legacy_list()
    {
        Assert.Empty(SessionStore.Migrate(new EmberSettings { SavedTabs = null! }));
        Assert.Empty(SessionStore.Migrate(new EmberSettings()));
    }
#pragma warning restore CS0618

    [Fact]
    public void Sanitize_drops_empty_windows_and_clamps_indexes()
    {
        var result = SessionStore.Sanitize(
        [
            new SavedWindow { Tabs = ["", "  "] },
            new SavedWindow { Tabs = null! },
            new SavedWindow { Tabs = ["https://a.test/", "", "https://b.test/"], PinnedCount = 9, ActiveIndex = 7 },
            new SavedWindow { Tabs = ["https://c.test/"], PinnedCount = -2, ActiveIndex = -1 },
        ]);

        Assert.Equal(2, result.Count);
        Assert.Equal(["https://a.test/", "https://b.test/"], result[0].Tabs);
        Assert.Equal(2, result[0].PinnedCount);
        Assert.Equal(1, result[0].ActiveIndex);
        Assert.Equal(0, result[1].PinnedCount);
        Assert.Equal(0, result[1].ActiveIndex);
    }

    [Fact]
    public void A_window_without_a_position_round_trips_through_JSON()
    {
        var path = Path.Combine(Paths.Data, "session-roundtrip-test.json");
        JsonStore.Save("session-roundtrip-test.json", new List<SavedWindow> { new() { Tabs = ["https://a.test/"] } });
        var loaded = Assert.Single(JsonStore.Load<List<SavedWindow>>("session-roundtrip-test.json"));
        Assert.Null(loaded.Left);
        Assert.False(loaded.HasBounds);
        File.Delete(path);
    }

    [Theory]
    [InlineData(null, 0d, 800, 600, false)]
    [InlineData(double.NaN, 0d, 800, 600, false)]
    [InlineData(10d, 10d, 100, 600, false)]
    [InlineData(10d, 10d, 800, 600, true)]
    [InlineData(-1900d, 10d, 800, 600, true)] // a monitor left of the primary one
    public void HasBounds_requires_a_real_rectangle(double? left, double? top, double width, double height, bool expected) =>
        Assert.Equal(expected, new SavedWindow { Left = left, Top = top, Width = width, Height = height }.HasBounds);
}
