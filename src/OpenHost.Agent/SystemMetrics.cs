using OpenHost.Contracts.Agent;

namespace OpenHost.Agent;

/// <summary>Cheap resource sampling that works on Linux and Windows without extra packages.</summary>
public sealed class SystemMetrics
{
    private (ulong Idle, ulong Total)? _lastCpu;

    public Heartbeat Sample()
    {
        var hb = new Heartbeat { CpuPercent = SampleCpu() };

        var (total, available) = ReadMemory();
        hb.MemoryTotalBytes = total;
        hb.MemoryUsedBytes = Math.Max(0, total - available);

        var root = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(Environment.SystemDirectory)! : "/");
        if (root.IsReady)
        {
            hb.DiskTotalBytes = root.TotalSize;
            hb.DiskFreeBytes = root.AvailableFreeSpace;
        }
        return hb;
    }

    private double SampleCpu()
    {
        // Linux: diff of /proc/stat between samples. Windows support comes with the Windows OS provider.
        if (!OperatingSystem.IsLinux() || !File.Exists("/proc/stat")) return 0;
        var parts = File.ReadLines("/proc/stat").First().Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(ulong.Parse).ToArray();
        ulong idle = parts[3] + (parts.Length > 4 ? parts[4] : 0), total = 0;
        foreach (var p in parts) total += p;
        var result = 0d;
        if (_lastCpu is { } last && total > last.Total)
            result = 100d * (1 - (double)(idle - last.Idle) / (total - last.Total));
        _lastCpu = (idle, total);
        return Math.Round(result, 1);
    }

    private static (long Total, long Available) ReadMemory()
    {
        if (OperatingSystem.IsLinux() && File.Exists("/proc/meminfo"))
        {
            long Read(string key) => File.ReadLines("/proc/meminfo").Where(l => l.StartsWith(key + ":"))
                .Select(l => long.Parse(l.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1]) * 1024).FirstOrDefault();
            return (Read("MemTotal"), Read("MemAvailable"));
        }
        var info = GC.GetGCMemoryInfo();
        return (info.TotalAvailableMemoryBytes, info.TotalAvailableMemoryBytes - info.MemoryLoadBytes);
    }
}
