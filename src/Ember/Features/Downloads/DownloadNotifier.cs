using Ember.Core;

namespace Ember.Features.Downloads;

/// <summary>
/// The downloads rail badge (Edge's own flyout is suppressed): how many are running with their combined
/// progress, then a mark for finished or failed ones until the panel is opened.
/// </summary>
internal static class DownloadNotifier
{
    private const string RailId = "downloads";
    private static readonly Dictionary<IBrowserHost, string> Unseen = new();

    public static void Initialize(IBrowserHost host)
    {
        var store = DownloadStore.For(host);
        void OnActivity(object? sender, EventArgs e) => Update(host, store);
        void OnFinished(DownloadStatus status)
        {
            if (DownloadsPanel.IsOpenIn(host)) return;
            // A failure outranks a success: it needs attention.
            if (status == DownloadStatus.Failed) Unseen[host] = "!";
            else Unseen.TryAdd(host, "✓");
            Update(host, store);
        }

        store.Activity += OnActivity;
        store.Finished += OnFinished;
        host.Window.Closed += (_, _) =>
        {
            // The regular store is shared and outlives this window.
            store.Activity -= OnActivity;
            store.Finished -= OnFinished;
            Unseen.Remove(host);
            store.Abandon(host);
        };
    }

    /// <summary>The panel was opened, so finished downloads have been seen.</summary>
    public static void Seen(IBrowserHost host)
    {
        Unseen.Remove(host);
        Update(host, DownloadStore.For(host));
    }

    private static void Update(IBrowserHost host, DownloadStore store)
    {
        var running = store.RunningCount;
        if (running > 0) host.SetRailBadge(RailId, running.ToString(), store.RunningFraction);
        else host.SetRailBadge(RailId, Unseen.GetValueOrDefault(host), null);
    }
}
