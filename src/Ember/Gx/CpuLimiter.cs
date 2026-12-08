using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ember.Gx;

/// <summary>
/// Caps the CPU of Ember and every WebView2 process it launches, using a Windows Job Object with a
/// hard CPU rate cap. Ember puts its own process into the job before WebView2 starts, so the browser,
/// GPU and renderer processes inherit it (nested jobs, Windows 8+).
/// Trade-off: the cap includes Ember's own UI thread, so very low limits make the UI sluggish too;
/// the minimum is clamped to 10%.
/// </summary>
public sealed class CpuLimiter : IDisposable
{
    private const int JobObjectCpuRateControlInformation = 15;
    private const uint CpuRateControlEnable = 0x1;
    private const uint CpuRateControlHardCap = 0x4;

    private SafeFileHandle? _job;
    private bool _capped;

    public bool IsAvailable => _job != null;
    public string Status { get; private set; } = "Not initialized";

    /// <summary>Must run before the WebView2 environment is created.</summary>
    public void Initialize()
    {
        var job = CreateJobObject(IntPtr.Zero, null);
        if (job.IsInvalid)
        {
            Status = $"Unavailable (CreateJobObject error {Marshal.GetLastWin32Error()})";
            return;
        }
        if (!AssignProcessToJobObject(job, GetCurrentProcess()))
        {
            Status = $"Unavailable (AssignProcessToJobObject error {Marshal.GetLastWin32Error()})";
            job.Dispose();
            return;
        }
        _job = job;
        Status = "Ready";
    }

    public bool Apply(bool enabled, int percent)
    {
        if (_job == null) return false;
        if (!enabled && !_capped)
        {
            // Clearing rate control on a job that never had it fails with ERROR_INVALID_PARAMETER.
            Status = "Off";
            return true;
        }
        var info = new JobObjectCpuRateControl
        {
            ControlFlags = enabled ? CpuRateControlEnable | CpuRateControlHardCap : 0,
            // Units are 1/100th of a percent of the whole machine's CPU time.
            CpuRate = enabled ? (uint)(Math.Clamp(percent, 10, 100) * 100) : 0,
        };
        var ok = SetInformationJobObject(_job, JobObjectCpuRateControlInformation, ref info, (uint)Marshal.SizeOf<JobObjectCpuRateControl>());
        if (ok) _capped = enabled;
        Status = ok
            ? (enabled ? $"Capped at {Math.Clamp(percent, 10, 100)}% of total CPU" : "Off")
            : $"Failed (SetInformationJobObject error {Marshal.GetLastWin32Error()})";
        return ok;
    }

    /// <summary>How many of the given processes are actually inside the limiter's job.</summary>
    public int CountInJob(IEnumerable<int> pids)
    {
        if (_job == null) return 0;
        var count = 0;
        foreach (var pid in pids)
        {
            using var handle = OpenProcess(ProcessQueryLimitedInformation, false, pid);
            if (!handle.IsInvalid && IsProcessInJob(handle, _job, out var inJob) && inJob) count++;
        }
        return count;
    }

    public void Dispose() => _job?.Dispose();

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectCpuRateControl
    {
        public uint ControlFlags;
        public uint CpuRate; // union with Weight / MinRate+MaxRate; we only use CpuRate
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int infoClass, ref JobObjectCpuRateControl info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool IsProcessInJob(SafeFileHandle process, SafeFileHandle job, out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeFileHandle OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();
}
