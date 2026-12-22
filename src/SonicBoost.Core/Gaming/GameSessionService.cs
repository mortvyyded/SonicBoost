using SonicBoost.Core.Infrastructure;
using SonicBoost.Core.Power;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;

namespace SonicBoost.Core.Gaming;

public sealed record SessionProcessInfo(int Pid, string Name, long StartTicksUtc, uint PriorityClass);
public sealed record SessionProcessRecord(int Pid, string Name, long StartTicksUtc, uint OriginalPriorityClass);
public sealed record SessionProcessRestore(SessionProcessRecord Record, SessionProcessInfo? Current);

public interface IGameSessionBackend
{
    Guid? GetActivePowerPlan();
    bool PowerPlanExists(Guid id);
    void SetActivePowerPlan(Guid id);
    SessionProcessInfo? GetProcess(int pid);
    bool TrySetPriority(SessionProcessInfo process, uint priorityClass, out string error);
}

public sealed class GameSessionState
{
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public bool PowerBoostRequested { get; set; }
    public Guid? OriginalPlan { get; set; }
    public Guid? AppliedPlan { get; set; }
    public List<SessionProcessRecord> Processes { get; set; } = [];
}

public sealed record GameSessionOutcome(bool Success, string Message, int ProcessesChanged = 0);

/// <summary>
/// Обратимая игровая сессия. Меняет только план питания на High Performance
/// (если он есть) и приоритет явно выбранных пользователем процессов на Idle.
/// Намерение и исходные значения журналируются до изменения; при следующем
/// запуске после сбоя сервис пытается вернуть сохранённое состояние, не
/// перетирая внешние изменения плана питания.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class GameSessionService
{
    public static readonly Guid HighPerformancePlan = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    public const uint IdlePriorityClass = 0x00000040;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly IGameSessionBackend _backend;
    private readonly string _statePath;

    public string StatePath => _statePath;
    public GameSessionService()
        : this(Path.Combine(AppPaths.DataDirectory, "game-session.json"), new WindowsGameSessionBackend())
    {
    }

    public static GameSessionService OpenAt(string statePath, IGameSessionBackend backend)
        => new(Path.GetFullPath(statePath), backend);

    private GameSessionService(string statePath, IGameSessionBackend backend)
    {
        _statePath = statePath;
        _backend = backend;
    }

    public bool HasJournal => File.Exists(_statePath);

    public SessionProcessInfo? DescribeProcess(int pid) => _backend.GetProcess(pid);

    public GameSessionOutcome Start(IEnumerable<int> processIds, bool switchPowerPlan)
    {
        if (HasJournal)
            return new GameSessionOutcome(false, "Найдена незавершённая прошлая сессия. Сначала восстановите её или перезапустите SonicBoost.");

        var state = new GameSessionState { StartedUtc = DateTime.UtcNow, PowerBoostRequested = switchPowerPlan };
        var warnings = new List<string>();
        if (switchPowerPlan)
        {
            var active = _backend.GetActivePowerPlan()
                ?? throw new InvalidOperationException("Не удалось определить активный план электропитания.");
            if (active == HighPerformancePlan)
            {
                state.PowerBoostRequested = false;
                warnings.Add("план «Высокая производительность» уже активен");
            }
            else if (!_backend.PowerPlanExists(HighPerformancePlan))
            {
                state.PowerBoostRequested = false;
                warnings.Add("план «Высокая производительность» недоступен в системе — план питания не менялся");
            }
            else
            {
                state.OriginalPlan = active;
                state.AppliedPlan = HighPerformancePlan;
            }
        }

        Save(state);
        try
        {
            if (state.AppliedPlan is { } target)
            {
                _backend.SetActivePowerPlan(target);
                if (_backend.GetActivePowerPlan() != target)
                    throw new InvalidOperationException("Windows не подтвердила переключение плана питания.");
            }
        }
        catch
        {
            var restoreErrors = new List<string>();
            TryRestorePower(state, restoreErrors);
            if (state.Processes.Count == 0 && !HasUnrestoredPower(state))
                DeleteJournal();
            throw;
        }

        var changed = 0;
        foreach (var pid in processIds.Distinct())
        {
            if (pid == Environment.ProcessId)
                continue;
            var current = _backend.GetProcess(pid);
            if (current is null || current.PriorityClass == IdlePriorityClass)
                continue;
            var record = new SessionProcessRecord(current.Pid, current.Name, current.StartTicksUtc, current.PriorityClass);
            state.Processes.Add(record);
            Save(state);
            if (_backend.TrySetPriority(current, IdlePriorityClass, out var error))
            {
                changed++;
            }
            else
            {
                state.Processes.Remove(record);
                Save(state);
                warnings.Add($"{current.Name} (PID {current.Pid}): {error}");
            }
        }

        var message = $"Сессия запущена. Процессов переведено в Idle: {changed}." +
                      (warnings.Count == 0 ? "" : " Замечания: " + string.Join("; ", warnings));
        return new GameSessionOutcome(true, message, changed);
    }

    public GameSessionOutcome Stop() => Restore(automatic: false);

    /// <summary>Вызывается при старте приложения: возвращает текст восстановления или null, если журнала не было.</summary>
    public GameSessionOutcome? RecoverIfNeeded()
    {
        if (!HasJournal)
            return null;
        return Restore(automatic: true);
    }

    private GameSessionOutcome Restore(bool automatic)
    {
        GameSessionState? state;
        try
        {
            state = JsonSerializer.Deserialize<GameSessionState>(File.ReadAllText(_statePath, Encoding.UTF8), JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new GameSessionOutcome(false, $"Не удалось прочитать журнал сессии {_statePath}: {ex.Message}. Журнал не удалён.");
        }
        if (state is null)
            return new GameSessionOutcome(false, "Журнал игровой сессии пуст; файл не удалён.");

        var errors = new List<string>();
        var remaining = new List<SessionProcessRecord>();
        foreach (var record in state.Processes)
        {
            var current = _backend.GetProcess(record.Pid);
            if (current is null || current.StartTicksUtc != record.StartTicksUtc)
                continue; // процесс завершился — восстанавливать нечего
            if (current.PriorityClass == record.OriginalPriorityClass)
                continue;
            if (current.PriorityClass != IdlePriorityClass)
            {
                errors.Add($"{record.Name} (PID {record.Pid}): приоритет изменён внешним образом, не перезаписываю.");
                remaining.Add(record);
                continue;
            }
            if (_backend.TrySetPriority(current, record.OriginalPriorityClass, out var error))
                continue;
            errors.Add($"{record.Name} (PID {record.Pid}): {error}");
            remaining.Add(record);
        }
        state.Processes = remaining;

        TryRestorePower(state, errors);

        if (errors.Count == 0)
        {
            DeleteJournal();
            return new GameSessionOutcome(true, automatic
                ? "Незавершённая игровая сессия восстановлена после прошлого запуска."
                : "Игровая сессия завершена: выбранные процессы и план питания возвращены в исходное состояние.");
        }

        Save(state);
        return new GameSessionOutcome(false,
            "Не всё удалось вернуть автоматически: " + string.Join("; ", errors) +
            ". Журнал сохранён; устраните причину (например, права администратора) и повторите откат.", 0);
    }

    private void TryRestorePower(GameSessionState state, List<string> errors)
    {
        if (state.OriginalPlan is not { } original || state.AppliedPlan is not { } applied)
            return;
        var current = _backend.GetActivePowerPlan();
        if (current == original)
        {
            state.AppliedPlan = null;
            state.PowerBoostRequested = false;
            return;
        }
        if (current != applied)
        {
            errors.Add("активный план питания изменён внешним образом — не перезаписываю его.");
            return;
        }
        try
        {
            _backend.SetActivePowerPlan(original);
            if (_backend.GetActivePowerPlan() != original)
            {
                errors.Add("Windows не подтвердила возврат исходного плана питания.");
                return;
            }
            state.AppliedPlan = null;
            state.PowerBoostRequested = false;
        }
        catch (Exception ex)
        {
            errors.Add("не удалось вернуть план питания: " + ex.Message);
        }
    }

    private static bool HasUnrestoredPower(GameSessionState state)
        => state.OriginalPlan is not null && state.AppliedPlan is not null;

    private void Save(GameSessionState state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        var temp = _statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(JsonSerializer.Serialize(state, JsonOptions));
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, _statePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private void DeleteJournal()
    {
        if (File.Exists(_statePath)) File.Delete(_statePath);
    }
}

[SupportedOSPlatform("windows")]
public sealed class WindowsGameSessionBackend : IGameSessionBackend
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetPriorityClass(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr handle, uint priorityClass);

    public Guid? GetActivePowerPlan() => PowerApi.GetActiveScheme();
    public bool PowerPlanExists(Guid id) => PowerApi.EnumerateSchemes().Contains(id);
    public void SetActivePowerPlan(Guid id) => PowerApi.SetActiveScheme(id);

    public SessionProcessInfo? GetProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var start = process.StartTime.ToUniversalTime().Ticks;
            var priority = GetPriorityClass(process.Handle);
            if (priority == 0) return null;
            return new SessionProcessInfo(process.Id, process.ProcessName, start, priority);
        }
        catch
        {
            return null;
        }
    }

    public bool TrySetPriority(SessionProcessInfo process, uint priorityClass, out string error)
    {
        error = "";
        try
        {
            using var target = Process.GetProcessById(process.Pid);
            if (target.StartTime.ToUniversalTime().Ticks != process.StartTicksUtc)
            {
                error = "PID уже принадлежит другому процессу.";
                return false;
            }
            if (!SetPriorityClass(target.Handle, priorityClass))
            {
                error = new Win32Exception(Marshal.GetLastWin32Error()).Message;
                return false;
            }
            if (GetPriorityClass(target.Handle) != priorityClass)
            {
                error = "Windows не подтвердила новый класс приоритета.";
                return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }
}
