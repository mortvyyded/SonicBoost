using System.Diagnostics;
using System.Runtime.Versioning;
using SonicBoost.Core.Backup;
using SonicBoost.Core.Infrastructure;

namespace SonicBoost.Core.Power;

[SupportedOSPlatform("windows")]
public class PowerPlanService
{
    private readonly BackupService _backup;
    private static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

    public PowerPlanService(BackupService backup)
    {
        _backup = backup;
    }

    public PowerPlanInfo GetCurrentPlan()
    {
        var active = PowerApi.GetActiveScheme();
        if (active == null)
            return new PowerPlanInfo { Name = "Не удалось определить" };

        return new PowerPlanInfo
        {
            Guid = active.Value.ToString(),
            Name = PowerApi.ReadFriendlyName(active.Value),
            IsActive = true
        };
    }

    public List<PowerPlanInfo> GetAllPlans()
    {
        var active = PowerApi.GetActiveScheme();

        return PowerApi.EnumerateSchemes()
            .Select(guid => new PowerPlanInfo
            {
                Guid = guid.ToString(),
                Name = PowerApi.ReadFriendlyName(guid),
                IsActive = active.HasValue && active.Value == guid
            })
            .ToList();
    }

    public bool IsUltimatePerformanceAvailable() =>
        PowerApi.EnumerateSchemes().Contains(UltimatePerformance);

    /// <summary>
    /// Включает «Максимальную производительность». Схема скрыта на части
    /// сборок Windows — тогда её приходится продублировать, и активировать
    /// нужно GUID копии, а не исходный.
    /// </summary>
    public void EnableUltimatePerformance()
    {
        var target = IsUltimatePerformanceAvailable() ? UltimatePerformance : PowerApi.DuplicateScheme(UltimatePerformance);
        Activate(target);
    }

    public void SetPlan(string guid) => Activate(Guid.Parse(guid));

    public void SetHighPerformance() => Activate(HighPerformance);

    private void Activate(Guid target)
    {
        var original = PowerApi.GetActiveScheme()
            ?? throw new InvalidOperationException("Не удалось определить текущий план электропитания.");
        if (original == target)
            return;
        _backup.BackupPowerPlan(original.ToString(), target.ToString());
        PowerApi.SetActiveScheme(target);
        if (PowerApi.GetActiveScheme() != target)
            throw new InvalidOperationException("Windows не подтвердила переключение плана электропитания.");
    }

    public void DisableHibernation() => RunPowercfg("/hibernate off");

    public void EnableHibernation() => RunPowercfg("/hibernate on");

    /// <summary>
    /// Гибернация переключается только через powercfg — публичного API нет.
    /// Вывод при этом не парсится, поэтому кодировка здесь не важна;
    /// нас интересует лишь код возврата.
    /// </summary>
    private static async Task RunPowercfgAsync(string args)
    {
        var result = await ProcessRunner.RunAsync(
            "powercfg.exe",
            new[] { "/hibernate", args },
            TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if (!result.Succeeded)
            throw new InvalidOperationException($"powercfg /hibernate {args} завершился с кодом {result.ExitCode} (таймаут: {result.TimedOut}).");
    }

    private static void RunPowercfg(string args) => RunPowercfgAsync(args).GetAwaiter().GetResult();
}

public class PowerPlanInfo
{
    public string Guid { get; set; } = "";
    public string Name { get; set; } = "Unknown";
    public bool IsActive { get; set; }
}
