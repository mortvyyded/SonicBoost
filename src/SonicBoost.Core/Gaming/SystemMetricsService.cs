using SonicBoost.Core.Power;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SonicBoost.Core.Gaming;

public sealed record SystemSnapshot(
    DateTime TimestampLocal,
    double CpuLoadPercent,
    long TotalPhysicalBytes,
    long AvailablePhysicalBytes,
    int ProcessCount,
    string PowerPlanName,
    string PowerPlanGuid)
{
    public double MemoryUsedPercent =>
        TotalPhysicalBytes <= 0 ? 0 : (TotalPhysicalBytes - AvailablePhysicalBytes) * 100d / TotalPhysicalBytes;
    public double UsedMemoryGigabytes => (TotalPhysicalBytes - AvailablePhysicalBytes) / 1024d / 1024d / 1024d;
    public double TotalMemoryGigabytes => TotalPhysicalBytes / 1024d / 1024d / 1024d;
}

/// <summary>
/// Дешёвый системный снимок без счётчиков производительности и без привязки к FPS.
/// CPU усредняется за окно наблюдения; это загрузка процессора, а не частота кадров.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SystemMetricsService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public readonly ulong Value => ((ulong)High << 32) | Low;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    public SystemSnapshot Capture(TimeSpan? sampleWindow = null)
    {
        var window = sampleWindow ?? TimeSpan.FromSeconds(1);
        if (!GetSystemTimes(out var idle0, out var kernel0, out var user0))
            throw new InvalidOperationException("GetSystemTimes недоступна в этой версии Windows.");
        Thread.Sleep(window < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : window);
        if (!GetSystemTimes(out var idle1, out var kernel1, out var user1))
            throw new InvalidOperationException("Не удалось повторно прочитать системные счётчики CPU.");

        var idleDelta = idle1.Value - idle0.Value;
        var totalDelta = (kernel1.Value - kernel0.Value) + (user1.Value - user0.Value);
        var cpu = totalDelta == 0 ? 0 : Math.Clamp((1d - (double)idleDelta / totalDelta) * 100d, 0d, 100d);

        var memory = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref memory))
            throw new InvalidOperationException("Не удалось получить состояние физической памяти.");

        var processes = Process.GetProcesses();
        var processCount = processes.Length;
        foreach (var process in processes)
            process.Dispose();

        var active = PowerApi.GetActiveScheme();
        return new SystemSnapshot(
            DateTime.Now,
            Math.Round(cpu, 1),
            checked((long)memory.TotalPhys),
            checked((long)memory.AvailPhys),
            processCount,
            active is { } guid ? PowerApi.ReadFriendlyName(guid) : "Не удалось определить",
            active?.ToString() ?? "");
    }
}
