using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using Ember.Core;
using Microsoft.Web.WebView2.Core;

namespace Ember.Gx;

/// <summary>
/// Samples memory (private bytes) and CPU for Ember and all its WebView2 processes every 2 seconds,
/// and attributes renderer processes to tabs via their frames. A renderer shared by several tabs
/// (same site) has its cost split evenly between them.
/// </summary>
public sealed class ResourceMonitor : ObservableObject
{
    private readonly CoreWebView2Environment _env;
    private readonly TabManager _tabs;
    private readonly DispatcherTimer _timer;
    private readonly Dictionary<int, TimeSpan> _lastCpu = new();
    private DateTime _lastSampleUtc = DateTime.UtcNow;
    private bool _sampling;
    private double _totalMemoryMb, _totalCpuPercent;
    private int _processCount;

    public ResourceMonitor(CoreWebView2Environment env, TabManager tabs)
    {
        _env = env;
        _tabs = tabs;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += async (_, _) => await SampleAsync();
    }

    public event EventHandler? Sampled;

    public double TotalMemoryMb { get => _totalMemoryMb; private set => Set(ref _totalMemoryMb, value); }
    public double TotalCpuPercent { get => _totalCpuPercent; private set => Set(ref _totalCpuPercent, value); }
    public int ProcessCount { get => _processCount; private set => Set(ref _processCount, value); }

    /// <summary>All process IDs seen in the last sample (Ember itself included).</summary>
    public IReadOnlyList<int> ProcessIds { get; private set; } = [];

    public void Start() => _timer.Start();
    public void Stop() => _timer.Stop();

    private async Task SampleAsync()
    {
        if (_sampling) return;
        _sampling = true;
        try
        {
            var infos = await _env.GetProcessExtendedInfosAsync();
            var now = DateTime.UtcNow;
            var elapsed = (now - _lastSampleUtc).TotalMilliseconds;
            _lastSampleUtc = now;

            var byMainFrame = new Dictionary<uint, BrowserTab>();
            foreach (var tab in _tabs.Tabs)
                if (tab.Core is { } core && core.FrameId != 0) byMainFrame[core.FrameId] = tab;

            var tabMem = new Dictionary<BrowserTab, double>();
            var tabCpu = new Dictionary<BrowserTab, double>();
            double totalMem = 0, totalCpu = 0;
            var pids = new List<int>();
            var seenPids = new HashSet<int>();

            void Account(int pid, IEnumerable<BrowserTab> owners)
            {
                if (!seenPids.Add(pid)) return;
                if (!TryMeasure(pid, elapsed, out var mb, out var cpu)) return;
                pids.Add(pid);
                totalMem += mb;
                totalCpu += cpu;
                var list = owners.Distinct().ToList();
                foreach (var t in list)
                {
                    tabMem[t] = tabMem.GetValueOrDefault(t) + mb / list.Count;
                    tabCpu[t] = tabCpu.GetValueOrDefault(t) + cpu / list.Count;
                }
            }

            Account(Environment.ProcessId, []);
            foreach (var info in infos)
            {
                var owners = info.AssociatedFrameInfos
                    .Select(f => byMainFrame.GetValueOrDefault(RootFrameId(f)))
                    .OfType<BrowserTab>();
                Account(info.ProcessInfo.ProcessId, owners);
            }

            // Forget CPU baselines for processes that have exited.
            foreach (var gone in _lastCpu.Keys.Where(p => !seenPids.Contains(p)).ToList()) _lastCpu.Remove(gone);

            foreach (var tab in _tabs.Tabs)
            {
                tab.MemoryMb = Math.Round(tabMem.GetValueOrDefault(tab));
                tab.CpuPercent = Math.Round(tabCpu.GetValueOrDefault(tab), 1);
            }
            TotalMemoryMb = Math.Round(totalMem);
            TotalCpuPercent = Math.Round(totalCpu, 1);
            ProcessCount = pids.Count;
            ProcessIds = pids;
            Sampled?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            // Browser process restarting or shutting down; the next tick will retry.
        }
        finally
        {
            _sampling = false;
        }
    }

    private static uint RootFrameId(CoreWebView2FrameInfo frame)
    {
        while (frame.ParentFrameInfo is { } parent) frame = parent;
        return frame.FrameId;
    }

    /// <summary>Private bytes in MB and CPU% of the whole machine since the previous sample.</summary>
    private bool TryMeasure(int pid, double elapsedMs, out double memoryMb, out double cpuPercent)
    {
        memoryMb = cpuPercent = 0;
        try
        {
            using var p = Process.GetProcessById(pid);
            memoryMb = p.PrivateMemorySize64 / (1024.0 * 1024.0);
            var cpu = p.TotalProcessorTime;
            if (_lastCpu.TryGetValue(pid, out var previous) && elapsedMs > 0)
                cpuPercent = (cpu - previous).TotalMilliseconds / (elapsedMs * Environment.ProcessorCount) * 100;
            _lastCpu[pid] = cpu;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false; // exited between listing and measuring, or access denied
        }
    }
}
