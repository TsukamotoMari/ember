using Ember.Core;

namespace Ember.Tests;

/// <summary>Group logic on unloaded tabs: no WebView is ever created, so no host panel or environment is needed.</summary>
public class TabGroupTests
{
    private static (TabManager Tabs, BrowserTab[] T) Strip(int count)
    {
        var tabs = new TabManager(null!, null!);
        var t = Enumerable.Range(0, count).Select(i => tabs.AddUnloaded($"https://t{i}.test/")).ToArray();
        return (tabs, t);
    }

    private static string Order(TabManager tabs) =>
        string.Join(" ", tabs.Tabs.Select(t => t.Url[8..^6] + (t.Group == null ? "" : "*")));

    [Fact]
    public void CreateGroup_pulls_members_next_to_the_first_one()
    {
        var (tabs, t) = Strip(5);
        var group = tabs.CreateGroup([t[3], t[1]], "Work");

        Assert.Equal("t0 t1* t3* t2 t4", Order(tabs));
        Assert.True(t[1].IsGroupStart);
        Assert.False(t[3].IsGroupStart);
        Assert.Contains(group, tabs.Groups);
    }

    [Fact]
    public void Pinned_tabs_are_never_grouped()
    {
        var (tabs, t) = Strip(3);
        tabs.SetPinned(t[2], true);
        var group = tabs.CreateGroup([t[0], t[2]]);
        Assert.Null(t[2].Group);

        tabs.SetPinned(t[0], true);
        Assert.Null(t[0].Group);
        Assert.DoesNotContain(group, tabs.Groups); // emptied groups disappear
    }

    [Fact]
    public void Dropping_inside_a_group_joins_it_and_dragging_out_leaves_it()
    {
        var (tabs, t) = Strip(5);
        var group = tabs.CreateGroup([t[1], t[2]]);

        tabs.MoveTab(t[4], 2); // between t1 and t2
        Assert.Same(group, t[4].Group);
        Assert.Equal("t0 t1* t4* t2* t3", Order(tabs));

        tabs.MoveTab(t[1], 4); // to the end, away from the group
        Assert.Null(t[1].Group);
        Assert.True(t[4].IsGroupStart);
    }

    [Fact]
    public void AddToGroup_and_RemoveFromGroup_keep_the_group_contiguous()
    {
        var (tabs, t) = Strip(5);
        var group = tabs.CreateGroup([t[1], t[2]]);

        tabs.AddToGroup(t[4], group);
        Assert.Equal("t0 t1* t2* t4* t3", Order(tabs));

        tabs.RemoveFromGroup(t[1]);
        Assert.Equal("t0 t2* t4* t1 t3", Order(tabs));
    }

    [Fact]
    public void Collapsing_marks_members_and_Ungroup_clears_them()
    {
        var (tabs, t) = Strip(3);
        var group = tabs.CreateGroup([t[0], t[1]]);

        group.IsCollapsed = true;
        Assert.True(t[0].IsInCollapsedGroup && t[1].IsInCollapsedGroup);
        Assert.False(t[2].IsInCollapsedGroup);

        tabs.Ungroup(group);
        Assert.All(t, x => Assert.Null(x.Group));
        Assert.Empty(tabs.Groups);
    }

    [Fact]
    public void Normalize_drops_tabs_separated_from_their_group()
    {
        var group = new TabGroup();
        var a = new BrowserTab { Group = group };
        var b = new BrowserTab();
        var c = new BrowserTab { Group = group };

        var live = TabGroup.Normalize([a, b, c]);

        Assert.Same(group, a.Group);
        Assert.Null(c.Group);
        Assert.Single(live);
    }

    [Fact]
    public void NextColor_prefers_unused_colors()
    {
        var used = new[] { new TabGroup { Color = TabGroup.Palette[1].Hex } };
        Assert.NotEqual(TabGroup.Palette[1].Hex, TabGroup.NextColor(used));
    }
}
