using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Ember.Core;
using Microsoft.Web.WebView2.Core;

namespace Ember.Features.Downloads;

public enum DownloadStatus { InProgress, Paused, Completed, Canceled, Failed }

/// <summary>What is saved to downloads.json. The source is only the site's host, not the full URL.</summary>
public sealed class DownloadRecord
{
    public string Path { get; set; } = "";
    public string Source { get; set; } = "";
    public long Bytes { get; set; }
    public long Total { get; set; }
    public DownloadStatus Status { get; set; }
    public DateTime StartedUtc { get; set; }
}

/// <summary>One row in the downloads panel; wraps the live WebView2 operation while there is one.</summary>
public sealed class DownloadItem : ObservableObject
{
    /// <summary>How long a failed download can still be resumed while it keeps its tab's WebView alive.</summary>
    private static readonly TimeSpan ResumeWindow = TimeSpan.FromMinutes(10);

    private CoreWebView2DownloadOperation? _operation;
    private IDisposable? _keepAlive;
    private DispatcherTimer? _expiry;
    private bool _expired;
    private DownloadStatus _status;
    private bool _pauseRequested;
    private long _bytes, _total, _sampleBytes;
    private long _sampleTick;
    private double _bytesPerSecond;

    /// <summary>Restores a saved entry. Anything unfinished died with the previous session.</summary>
    public DownloadItem(DownloadRecord record)
    {
        FilePath = record.Path;
        Source = record.Source;
        StartedUtc = record.StartedUtc;
        _bytes = record.Bytes;
        _total = record.Total;
        _status = record.Status is DownloadStatus.InProgress or DownloadStatus.Paused ? DownloadStatus.Failed : record.Status;
    }

    /// <param name="keepAlive">Holds the originating WebView open; without it the operation goes silent
    /// when its tab is closed. Released once the download can't continue.</param>
    public DownloadItem(CoreWebView2DownloadOperation operation, string path, IDisposable? keepAlive = null)
    {
        _operation = operation;
        _keepAlive = keepAlive;
        FilePath = path;
        Source = Uri.TryCreate(operation.Uri, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : "";
        StartedUtc = DateTime.UtcNow;
        _total = Total(operation);
        _sampleTick = Environment.TickCount64;
        operation.StateChanged += OnStateChanged;
    }

    /// <summary>Raised when the status changes (not on byte progress).</summary>
    public event EventHandler? StatusChanged;

    /// <summary>The window it was started in; null for restored entries.</summary>
    public IBrowserHost? Owner { get; init; }
    public string FilePath { get; }
    public string Source { get; }
    public DateTime StartedUtc { get; }
    public string Name => Path.GetFileName(FilePath);

    public DownloadStatus Status => _status;
    public bool IsRunning => _status is DownloadStatus.InProgress or DownloadStatus.Paused;
    public bool CanPause => _status == DownloadStatus.InProgress;
    public bool CanResume => _operation != null && !_expired
        && (_status == DownloadStatus.Paused || (_status == DownloadStatus.Failed && Safe(() => _operation.CanResume)));
    public bool CanOpen => _status == DownloadStatus.Completed;

    public long Bytes => _bytes;
    public long TotalBytes => _total;
    /// <summary>0-1, or null when the server didn't say how big the file is.</summary>
    public double? Fraction => _total > 0 ? Math.Clamp((double)_bytes / _total, 0, 1) : null;
    public double Percent => (Fraction ?? 0) * 100;
    public bool IsSizeUnknown => IsRunning && _total <= 0;

    public string Detail
    {
        get
        {
            var from = Source.Length > 0 ? " · " + Source : "";
            var of = _total > 0 ? $" of {Size(_total)}" : "";
            return _status switch
            {
                DownloadStatus.InProgress => $"{Size(_bytes)}{of} · {Size((long)_bytesPerSecond)}/s{TimeLeft()}",
                DownloadStatus.Paused => $"Paused · {Size(_bytes)}{of}",
                DownloadStatus.Completed => File.Exists(FilePath) ? $"{Size(_bytes)}{from}" : "Moved or deleted",
                DownloadStatus.Canceled => "Canceled" + from,
                _ => "Failed" + from,
            };
        }
    }

    public override string ToString() => Name; // what screen readers call the row

    public DownloadRecord ToRecord() =>
        new() { Path = FilePath, Source = Source, Bytes = _bytes, Total = _total, Status = _status, StartedUtc = StartedUtc };

    /// <summary>Called a couple of times a second while running.</summary>
    public void Sample()
    {
        if (_operation == null || _status != DownloadStatus.InProgress) return;
        _bytes = Safe(() => _operation.BytesReceived);
        if (_total <= 0) _total = Total(_operation);

        var now = Environment.TickCount64;
        var seconds = (now - _sampleTick) / 1000.0;
        if (seconds >= 0.4)
        {
            var rate = Math.Max(0, _bytes - _sampleBytes) / seconds;
            _bytesPerSecond = _bytesPerSecond <= 0 ? rate : _bytesPerSecond * 0.6 + rate * 0.4; // smoothed
            _sampleBytes = _bytes;
            _sampleTick = now;
        }
        RaiseProgress();
    }

    public void Pause()
    {
        if (_operation == null || !CanPause) return;
        _pauseRequested = true;
        Try(_operation.Pause);
        SetStatus(DownloadStatus.Paused);
    }

    public void Resume()
    {
        if (_operation == null || !CanResume) return;
        _pauseRequested = false;
        _sampleBytes = _bytes;
        _sampleTick = Environment.TickCount64;
        _bytesPerSecond = 0;
        Try(_operation.Resume);
        SetStatus(DownloadStatus.InProgress);
    }

    public void Cancel()
    {
        if (_operation == null || !(IsRunning || CanResume)) return;
        _pauseRequested = false;
        Try(_operation.Cancel);
        SetStatus(DownloadStatus.Canceled);
    }

    /// <summary>Its window is closing and takes the WebView with it, so no more news will arrive.</summary>
    public void Abandon()
    {
        if (!IsRunning && !CanResume) return;
        if (_operation is { } operation)
        {
            Try(operation.Cancel);
            operation.StateChanged -= OnStateChanged;
            _operation = null;
        }
        _pauseRequested = false;
        SetStatus(DownloadStatus.Canceled); // the user confirmed closing the window
        ReleaseTab(); // now: the window and its views are going away
    }

    /// <summary>A newer operation took over this file; forget this one without canceling anything.</summary>
    public void Supersede()
    {
        if (_operation != null) _operation.StateChanged -= OnStateChanged;
        _operation = null;
        ReleaseTab();
    }

    private void OnStateChanged(object? sender, object e)
    {
        if (_operation == null || _status == DownloadStatus.Canceled) return;
        _bytes = Safe(() => _operation.BytesReceived);
        switch (Safe(() => _operation.State))
        {
            case CoreWebView2DownloadState.Completed:
                if (_total <= 0) _total = _bytes;
                SetStatus(DownloadStatus.Completed);
                break;
            case CoreWebView2DownloadState.Interrupted when _pauseRequested:
                SetStatus(DownloadStatus.Paused);
                break;
            case CoreWebView2DownloadState.Interrupted:
                SetStatus(Safe(() => _operation.InterruptReason) == CoreWebView2DownloadInterruptReason.UserCanceled
                    ? DownloadStatus.Canceled
                    : DownloadStatus.Failed);
                break;
            case CoreWebView2DownloadState.InProgress when !_pauseRequested:
                SetStatus(DownloadStatus.InProgress);
                break;
        }
    }

    private void SetStatus(DownloadStatus status)
    {
        if (_status == status) return;
        _status = status;
        foreach (var name in new[] { nameof(Status), nameof(IsRunning), nameof(CanPause), nameof(CanResume), nameof(CanOpen) })
            Raise(name);
        RaiseProgress();
        StatusChanged?.Invoke(this, EventArgs.Empty);

        _expiry?.Stop();
        _expiry = null;
        if (IsRunning || _keepAlive == null) return;
        if (!CanResume)
        {
            // Later, not now: this can run inside the WebView's own callback, and releasing may dispose it.
            Dispatcher.CurrentDispatcher.BeginInvoke(ReleaseTab);
            return;
        }
        // Failed but resumable: don't pin a tab (and warn on window close) for the rest of the session.
        _expiry = new DispatcherTimer { Interval = ResumeWindow };
        _expiry.Tick += (_, _) =>
        {
            _expired = true;
            Raise(nameof(CanResume));
            ReleaseTab();
        };
        _expiry.Start();
    }

    private void ReleaseTab()
    {
        _expiry?.Stop();
        _expiry = null;
        _keepAlive?.Dispose();
        _keepAlive = null;
    }

    private void RaiseProgress()
    {
        Raise(nameof(Percent));
        Raise(nameof(IsSizeUnknown));
        Raise(nameof(Detail));
    }

    private string TimeLeft()
    {
        if (_total <= 0 || _bytesPerSecond < 1) return "";
        var left = TimeSpan.FromSeconds(Math.Min((_total - _bytes) / _bytesPerSecond, 360_000));
        return left.TotalHours >= 1 ? $" · {left.TotalHours:0} h left"
            : left.TotalMinutes >= 1 ? $" · {left.TotalMinutes:0} min left"
            : $" · {Math.Max(1, left.Seconds)} s left";
    }

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes} B",
    };

    private static long Total(CoreWebView2DownloadOperation operation) => (long)(operation.TotalBytesToReceive ?? 0);

    // The operation can outlive its WebView; a dead one must not take the browser down.
    private T Safe<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            return default!;
        }
    }

    private void Try(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
        }
    }
}
