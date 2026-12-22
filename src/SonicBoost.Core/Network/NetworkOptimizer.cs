using Microsoft.Win32;
using SonicBoost.Core.Backup;
using SonicBoost.Core.Infrastructure;
using SonicBoost.Core.Tweaks;
using SonicBoost.Core.Tweaks.Models;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Text;

namespace SonicBoost.Core.Network;

[SupportedOSPlatform("windows")]
public class NetworkOptimizer
{
    private readonly BackupService _backup;
    private readonly TweakEngine _engine;

    public NetworkOptimizer(TweakEngine engine, BackupService backup)
    {
        _engine = engine;
        _backup = backup;
    }

    public List<TweakItem> GetNetworkTweaks() =>
    [
        new()
        {
            Id = "disable_nagle",
            Name = "Отключить алгоритм Нейгла",
            Description = "Снижает задержку за счёт немедленной отправки пакетов",
            Category = "Задержка",
            Risk = TweakRisk.Safe,
            RegistryPath = @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters",
            RegistryKey = "TcpNoDelay",
            EnabledValue = 1,
            DisabledValue = 0,
            ValueKind = RegistryValueKind.DWord
        },
        new()
        {
            Id = "disable_tcp_timestamps",
            Name = "Отключить TCP-метки времени",
            Description = "Отключает метки времени TCP для уменьшения накладных расходов",
            Category = "Задержка",
            Risk = TweakRisk.Moderate,
            RegistryPath = @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters",
            RegistryKey = "Tcp1323Opts",
            EnabledValue = 0,
            DisabledValue = 1,
            ValueKind = RegistryValueKind.DWord
        },
        new()
        {
            Id = "network_throttling_off",
            Name = "Отключить сетевой троттлинг",
            Description = "Снимает лимит в 10 пакетов для немультимедийного трафика",
            Category = "Пропускная способность",
            Risk = TweakRisk.Safe,
            RegistryPath = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile",
            RegistryKey = "NetworkThrottlingIndex",
            EnabledValue = unchecked((int)0xFFFFFFFF),
            DisabledValue = 10,
            ValueKind = RegistryValueKind.DWord
        },
        new()
        {
            Id = "disable_large_send_offload",
            Name = "Оптимизировать частоту TCP ACK",
            Description = "Увеличивает частоту подтверждений TCP для снижения задержки в играх",
            Category = "Задержка",
            Risk = TweakRisk.Moderate,
            RegistryPath = @"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters",
            RegistryKey = "TcpAckFrequency",
            EnabledValue = 1,
            DisabledValue = 2,
            ValueKind = RegistryValueKind.DWord
        },
    ];

    public void ApplyTweak(TweakItem tweak) => _engine.ApplyTweak(tweak);

    public void RevertTweak(TweakItem tweak) => _engine.RevertTweak(tweak);

    public (bool success, string output) SetDns(string primary, string secondary)
    {
        var results = new List<string>();
        if (!IPAddress.TryParse(primary, out _) || !IPAddress.TryParse(secondary, out _))
            return (false, "Некорректный IP-адрес DNS-сервера");

        var interfaces = NetworkInterface.GetAllNetworkInterfaces()
            .Where(IsPhysicalInternetAdapter)
            .ToList();
        if (interfaces.Count == 0)
            return (false, "Не найдено активных физических интерфейсов с шлюзом (VPN- и loopback-адаптеры не изменяются)");

        var allOk = true;
        foreach (var ni in interfaces)
        {
            var name = ni.Name;
            var regPath = $@"HKLM\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{ni.Id}";
            try
            {
                _backup.BackupRegistryValue(regPath, "NameServer", Microsoft.Win32.RegistryValueKind.String, primary);
                var r1 = RunNetsh("interface", "ip", "set", "dns", $"name={name}", "static", primary).GetAwaiter().GetResult();
                var r2 = RunNetsh("interface", "ip", "add", "dns", $"name={name}", secondary, "index=2").GetAwaiter().GetResult();
                _backup.RefreshRegistryAppliedValue(regPath, "NameServer");

                var ok = r1.Succeeded && r2.Succeeded;
                allOk &= ok;
                results.Add($"{name}: {(ok ? "OK" : $"ошибка netsh {r1.ExitCode}/{r2.ExitCode}")}");
            }
            catch (Exception ex)
            {
                allOk = false;
                results.Add($"{name}: {ex.Message}");
            }
        }
        return (allOk, string.Join("; ", results));
    }

    private static bool IsPhysicalInternetAdapter(NetworkInterface ni)
    {
        if (ni.OperationalStatus != OperationalStatus.Up ||
            ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown)
            return false;
        try
        {
            var properties = ni.GetIPProperties();
            var hasIPv4 = properties.UnicastAddresses.Any(a => a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            var hasGateway = properties.GatewayAddresses.Any(g => g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            return hasIPv4 && hasGateway;
        }
        catch
        {
            return false;
        }
    }

    public void SetAutoTuningLevel(string level = "normal")
    {
        if (level is not ("normal" or "disabled" or "restricted" or "highlyrestricted" or "experimental"))
            throw new ArgumentException($"Недопустимый уровень автонастройки TCP: {level}", nameof(level));
        var result = RunNetsh("interface", "tcp", "set", "global", $"autotuninglevel={level}").GetAwaiter().GetResult();
        if (!result.Succeeded)
            throw new InvalidOperationException($"netsh не применил автонастройку TCP (код {result.ExitCode}).");
    }

    private static System.Text.Encoding GetOemEncoding()
    {
        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            return System.Text.Encoding.GetEncoding(
                System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        }
        catch { return System.Text.Encoding.GetEncoding(866); }
    }

    private static Task<ProcessResult> RunNetsh(params string[] args)
    {
        return ProcessRunner.RunAsync("netsh.exe", args, TimeSpan.FromSeconds(10), GetOemEncoding());
    }

    public bool IsTweakApplied(TweakItem tweak) => _engine.IsTweakApplied(tweak);
}
