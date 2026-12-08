using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using Ember.Core;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.Downloads;

/// <summary>
/// A list of downloads, newest first. Regular windows share one store saved to downloads.json; each
/// private window gets its own in-memory store that vanishes with the window.
/// </summary>
public sealed class DownloadStore
{
    private const string FileName = "downloads.json";
    private const int MaxEntries = 200;

    private static DownloadStore? _regular;
    private static readonly Dictionary<IBrowserHost, DownloadStore> Private = new();

    private readonly bool _persist;
    private readonly DispatcherTimer _timer;

    private DownloadStore(bool persist)
    {
        _persist = persist;
        if (persist)
        {
            foreach (var record in JsonStore.Load<List<DownloadRecord>>(FileName)) Items.Add(Watch(new DownloadItem(record)));
        }
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => Tick();
    }

    public ObservableCollection<DownloadItem> Items { get; } = new();

    /// <summary>Something started, finished or progressed.</summary>
    public event EventHandler? Activity;

    /// <summary>A download just completed or failed.</summary>
    public event Action<DownloadStatus>? Finished;

    public static DownloadStore For(IBrowserHost host)
    {
        if (!host.IsPrivate) return _regular ??= new DownloadStore(persist: true);
        if (!Private.TryGetValue(host, out var store))
        {
            Private[host] = store = new DownloadStore(persist: false);
            host.Window.Closed += (_, _) =>
            {
                store._timer.Stop();
                Private.Remove(host);
            };
        }
        return store;
    }

    /// <summary>Takes over downloads from a WebView: no Edge flyout, tracked here instead.</summary>
    public static void Attach(IBrowserHost host, CoreWebView2 core, Func<IDisposable>? keepAlive = null)
    {
        core.DownloadStarting += (_, e) =>
        {
            e.Handled = true;
            // The keep-alive must be taken here, before any await: a download-only tab closes itself right after.
            For(host).Add(new DownloadItem(e.DownloadOperation, e.ResultFilePath, keepAlive?.Invoke()) { Owner = host });
        };
    }

    public int RunningCount => Items.Count(i => i.IsRunning);

    /// <summary>Combined progress of running downloads with a known size.</summary>
    public double? RunningFraction
    {
        get
        {
            var known = Items.Where(i => i.IsRunning && i.TotalBytes > 0).ToList();
            return known.Count == 0 ? null : Math.Clamp((double)known.Sum(i => i.Bytes) / known.Sum(i => i.TotalBytes), 0, 1);
        }
    }

    public void Abandon(IBrowserHost owner)
    {
        foreach (var item in Items.Where(i => i.Owner == owner).ToList()) item.Abandon();
        Changed(); // also covers entries that were already Failed
    }

    public void Remove(DownloadItem item)
    {
        item.Cancel();
        Items.Remove(item);
        Changed();
    }

    /// <summary>Forgets finished entries (files are left alone), optionally only recent ones.</summary>
    public void ClearFinished(DateTime? sinceUtc = null)
    {
        foreach (var item in Items.Where(i => !i.IsRunning && (sinceUtc == null || i.StartedUtc >= sinceUtc)).ToList())
        {
            item.Cancel(); // only matters for a failed, resumable one: lets go of its tab
            Items.Remove(item);
        }
        Changed();
    }

    private void Add(DownloadItem item)
    {
        // When a connection drops, Chromium retries and WebView2 announces each retry as a new download of
        // the same file; the earlier operation never reports again. Two live downloads can't share a path,
        // so an unfinished entry with this one is that earlier attempt.
        foreach (var stale in Items.Where(i => i.Status != DownloadStatus.Completed && i.Owner == item.Owner
                     && string.Equals(i.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            stale.Supersede();
            Items.Remove(stale);
        }
        Items.Insert(0, Watch(item));
        while (Items.Count > MaxEntries && Items.LastOrDefault(i => !i.IsRunning) is { } oldest)
        {
            oldest.Cancel();
            Items.Remove(oldest);
        }
        _timer.Start();
        Changed();
    }

    private DownloadItem Watch(DownloadItem item)
    {
        item.StatusChanged += (_, _) =>
        {
            if (RunningCount > 0) _timer.Start();
            Changed();
            if (item.Status is DownloadStatus.Completed or DownloadStatus.Failed) Finished?.Invoke(item.Status);
        };
        return item;
    }

    private void Tick()
    {
        foreach (var item in Items) item.Sample();
        if (Items.All(i => i.Status != DownloadStatus.InProgress)) _timer.Stop();
        Activity?.Invoke(this, EventArgs.Empty);
    }

    private void Changed()
    {
        if (_persist)
        {
            try
            {
                JsonStore.Save(FileName, Items.Select(i => i.ToRecord()).ToList());
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The list is a convenience; try again on the next change.
            }
        }
        Activity?.Invoke(this, EventArgs.Empty);
    }
}
