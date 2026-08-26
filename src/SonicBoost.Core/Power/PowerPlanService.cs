using System.Diagnostics;
using System.Runtime.Versioning;

namespace SonicBoost.Core.Power;

[SupportedOSPlatform("windows")]
public class PowerPlanService
{
    private static readonly Guid UltimatePerformance = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");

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
        if (IsUltimatePerformanceAvailable())
        {
            PowerApi.SetActiveScheme(UltimatePerformance);
            return;
        }

        var duplicated = PowerApi.DuplicateScheme(UltimatePerformance);
        PowerApi.SetActiveScheme(duplicated);
    }

    public void SetPlan(string guid) => PowerApi.SetActiveScheme(Guid.Parse(guid));

    public void SetHighPerformance() => PowerApi.SetActiveScheme(HighPerformance);

    public void DisableHibernation() => RunPowercfg("/hibernate off");

    public void EnableHibernation() => RunPowercfg("/hibernate on");

    /// <summary>
    /// Гибернация переключается только через powercfg — публичного API нет.
    /// Вывод при этом не парсится, поэтому кодировка здесь не важна;
    /// нас интересует лишь код возврата.
    /// </summary>
    private static void RunPowercfg(string args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powercfg",
            Arguments = args,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Не удалось запустить powercfg");

        process.WaitForExit(10000);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"powercfg {args} вернул код {process.ExitCode}");
    }
}

public class PowerPlanInfo
{
    public string Guid { get; set; } = "";
    public string Name { get; set; } = "Unknown";
    public bool IsActive { get; set; }
}
