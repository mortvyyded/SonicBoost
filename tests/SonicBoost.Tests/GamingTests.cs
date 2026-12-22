using Microsoft.Win32;
using SonicBoost.Core.Backup;
using SonicBoost.Core.Gaming;
using SonicBoost.Core.Tweaks;
using SonicBoost.Core.Tweaks.Models;
using Xunit;

namespace SonicBoost.Tests;

internal sealed class FakeGameSessionBackend : IGameSessionBackend
{
    public Guid OriginalPlan { get; } = Guid.NewGuid();
    public Guid OtherPlan { get; } = Guid.NewGuid();
    public Guid? ActivePlan { get; set; }
    public HashSet<Guid> Plans { get; }
    public Dictionary<int, SessionProcessInfo> Processes { get; } = [];
    public HashSet<int> Denied { get; } = [];
    public int SetPriorityCalls { get; private set; }
    public int SetPlanCalls { get; private set; }

    public FakeGameSessionBackend()
    {
        Plans = [OriginalPlan, GameSessionService.HighPerformancePlan, OtherPlan];
        ActivePlan = OriginalPlan;
    }

    public void AddProcess(int pid, string name, uint priority)
        => Processes[pid] = new SessionProcessInfo(pid, name, 1000 + pid, priority);

    public Guid? GetActivePowerPlan() => ActivePlan;
    public bool PowerPlanExists(Guid id) => Plans.Contains(id);

    public void SetActivePowerPlan(Guid id)
    {
        if (!Plans.Contains(id)) throw new InvalidOperationException("unknown plan");
        SetPlanCalls++;
        ActivePlan = id;
    }

    public SessionProcessInfo? GetProcess(int pid) => Processes.TryGetValue(pid, out var p) ? p : null;

    public bool TrySetPriority(SessionProcessInfo process, uint priorityClass, out string error)
    {
        SetPriorityCalls++;
        error = "";
        if (!Processes.TryGetValue(process.Pid, out var current) || current.StartTicksUtc != process.StartTicksUtc)
        {
            error = "process exited";
            return false;
        }
        if (Denied.Contains(process.Pid))
        {
            error = "access denied";
            return false;
        }
        Processes[process.Pid] = current with { PriorityClass = priorityClass };
        return true;
    }
}

public class GameSessionServiceTests
{
    private const uint Normal = 0x20;
    private const uint High = 0x80;
    private const uint Idle = GameSessionService.IdlePriorityClass;

    [Fact]
    public void StartAndStopRestorePowerPlanAndSelectedProcesses()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "session.json");
        var backend = new FakeGameSessionBackend();
        backend.AddProcess(101, "game", Normal);
        backend.AddProcess(102, "already-idle", Idle);
        var service = GameSessionService.OpenAt(path, backend);

        var start = service.Start([101, 102], switchPowerPlan: true);

        Assert.True(start.Success, start.Message);
        Assert.Equal(1, start.ProcessesChanged);
        Assert.Equal(GameSessionService.HighPerformancePlan, backend.ActivePlan);
        Assert.Equal(Idle, backend.GetProcess(101)!.PriorityClass);
        Assert.Equal(Idle, backend.GetProcess(102)!.PriorityClass);
        Assert.True(File.Exists(path));

        var stop = service.Stop();
        Assert.True(stop.Success, stop.Message);
        Assert.Equal(backend.OriginalPlan, backend.ActivePlan);
        Assert.Equal(Normal, backend.GetProcess(101)!.PriorityClass);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void RecoverRestoresJournalAfterCrash()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "session.json");
        var backend = new FakeGameSessionBackend();
        backend.AddProcess(201, "game", High);
        var first = GameSessionService.OpenAt(path, backend);
        Assert.True(first.Start([201], true).Success);
        Assert.Equal(Idle, backend.GetProcess(201)!.PriorityClass);

        var restarted = GameSessionService.OpenAt(path, backend);
        var recovery = restarted.RecoverIfNeeded();

        Assert.NotNull(recovery);
        Assert.True(recovery!.Success, recovery.Message);
        Assert.Equal(backend.OriginalPlan, backend.ActivePlan);
        Assert.Equal(High, backend.GetProcess(201)!.PriorityClass);
        Assert.Null(restarted.RecoverIfNeeded());
    }

    [Fact]
    public void ExternalPowerPlanChangeIsNotOverwritten()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "session.json");
        var backend = new FakeGameSessionBackend();
        var service = GameSessionService.OpenAt(path, backend);
        Assert.True(service.Start([], true).Success);
        backend.ActivePlan = backend.OtherPlan;

        var stop = service.Stop();

        Assert.False(stop.Success);
        Assert.Equal(backend.OtherPlan, backend.ActivePlan);
        Assert.Contains("внешним", stop.Message);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void ExternalPriorityChangeIsNotOverwritten()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "session.json");
        var backend = new FakeGameSessionBackend();
        backend.AddProcess(301, "game", Normal);
        var service = GameSessionService.OpenAt(path, backend);
        Assert.True(service.Start([301], true).Success);
        backend.Processes[301] = backend.Processes[301] with { PriorityClass = High };

        var stop = service.Stop();

        Assert.False(stop.Success);
        Assert.Equal(High, backend.GetProcess(301)!.PriorityClass);
        Assert.Equal(backend.OriginalPlan, backend.ActivePlan);
        Assert.Contains("внешним", stop.Message);
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void AccessDeniedProcessDoesNotLeaveJournalRecord()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "session.json");
        var backend = new FakeGameSessionBackend();
        backend.AddProcess(401, "protected", Normal);
        backend.Denied.Add(401);
        var service = GameSessionService.OpenAt(path, backend);

        var start = service.Start([401], switchPowerPlan: false);

        Assert.True(start.Success, start.Message);
        Assert.Equal(0, start.ProcessesChanged);
        Assert.Equal(Normal, backend.GetProcess(401)!.PriorityClass);
        Assert.Contains("access denied", start.Message);
        var stop = service.Stop();
        Assert.True(stop.Success, stop.Message);
        Assert.False(File.Exists(path));
        Assert.Equal(Normal, backend.GetProcess(401)!.PriorityClass);
    }

    [Fact]
    public void StartupDisableIsBackedUpAndRevertRestoresValue()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        var run = @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run";
        registry.Write(run, "TestApp", RegistryValueKind.String, "\"C:\\Tools\\app.exe\" --minimized");
        var backup = BackupService.OpenAt(temp.Path, registry);
        var noise = new StartupNoiseService(backup, registry);
        var entry = new StartupEntry("TestApp", "app.exe", run, "Текущий пользователь");

        Assert.True(noise.Disable(entry));
        Assert.False(registry.Read(run, "TestApp").Exists);
        Assert.Equal(1, backup.BackupCount);

        var restore = backup.RevertRegistryValue(run, "TestApp");
        Assert.Equal(RestoreStatus.Restored, restore.Status);
        var restored = registry.Read(run, "TestApp");
        Assert.True(restored.Exists);
        Assert.Equal(RegistryValueKind.String, restored.Kind);
        Assert.Equal("\"C:\\Tools\\app.exe\" --minimized", restored.Value);
    }

    [Fact]
    public void StartupDisableRejectsUnsupportedLocation()
    {
        using var temp = new TempDirectory();
        var registry = new FakeRegistryValueStore();
        var backup = BackupService.OpenAt(temp.Path, registry);
        var noise = new StartupNoiseService(backup, registry);
        var entry = new StartupEntry("x", "x.exe", @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce", "Текущий пользователь");
        Assert.Throws<ArgumentException>(() => noise.Disable(entry));
    }

    [Fact]
    public void EveryProfileResolvesOnlyExistingNonAdvancedTweaks()
    {
        var catalog = TweakDefinitions.All();
        foreach (var profile in GameProfileCatalog.All())
        {
            var resolved = GameProfileCatalog.Resolve(profile, catalog);
            Assert.Equal(profile.TweakIds.Count, resolved.Count);
            Assert.DoesNotContain(resolved, t => t.Risk == TweakRisk.Advanced);
        }
    }

    [Fact]
    public void SystemSnapshotReturnsPlausibleReadOnlyMetrics()
    {
        var snapshot = new SystemMetricsService().Capture(TimeSpan.FromMilliseconds(150));
        Assert.InRange(snapshot.CpuLoadPercent, 0, 100);
        Assert.True(snapshot.TotalPhysicalBytes > 0);
        Assert.InRange(snapshot.MemoryUsedPercent, 0, 100);
        Assert.True(snapshot.ProcessCount > 0);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.PowerPlanName));
        Assert.InRange(snapshot.TimestampLocal, DateTime.Now.AddSeconds(-5), DateTime.Now.AddSeconds(5));
    }
}
