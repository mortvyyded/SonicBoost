using SonicBoost.Core.Backup;
using SonicBoost.Core.Tweaks.Models;
using System.Security.Principal;
using System.Runtime.Versioning;

namespace SonicBoost.Core.Tweaks;

[SupportedOSPlatform("windows")]
public class TweakEngine
{
    private readonly BackupService _backup;
    private readonly IRegistryValueStore _registry;

    public TweakEngine(BackupService backup)
        : this(backup, new WindowsRegistryValueStore())
    {
    }

    public TweakEngine(BackupService backup, IRegistryValueStore registry)
    {
        _backup = backup;
        _registry = registry;
    }

    public static bool IsAdmin()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public List<TweakItem> GetAllTweaks() => TweakDefinitions.All();

    public void ApplyTweak(TweakItem tweak)
    {
        ValidateTweak(tweak);
        if (tweak.RegistryPath!.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) && !IsAdmin())
            throw new UnauthorizedAccessException("Требуются права администратора для записи в HKLM.");

        _backup.BackupRegistryValue(tweak.RegistryPath, tweak.RegistryKey!, tweak.ValueKind, tweak.EnabledValue!);
        _registry.Write(tweak.RegistryPath, tweak.RegistryKey!, tweak.ValueKind, tweak.EnabledValue!);

        if (!IsTweakApplied(tweak))
            throw new InvalidOperationException("Значение не записалось — проверьте права или политику безопасности. Исходное состояние сохранено для отката.");
    }

    /// <summary>Возвращает именно исходное значение из резервной копии, а не захардкоженный «по умолчанию».</summary>
    public void RevertTweak(TweakItem tweak)
    {
        ValidateTweak(tweak);
        var result = _backup.RevertRegistryValue(tweak.RegistryPath!, tweak.RegistryKey!);
        switch (result.Status)
        {
            case RestoreStatus.Restored:
            case RestoreStatus.AlreadyOriginal:
                return;
            case RestoreStatus.NoBackup:
                if (IsTweakApplied(tweak))
                    throw new InvalidOperationException(
                        "Для этого параметра нет сохранённого исходного значения — SonicBoost не будет угадывать его и ничего не меняет.");
                return;
            case RestoreStatus.Conflict:
                throw new BackupConflictException(result.Message);
            default:
                throw new InvalidOperationException(result.Message);
        }
    }

    public bool IsTweakApplied(TweakItem tweak)
    {
        if (string.IsNullOrWhiteSpace(tweak.RegistryPath) || string.IsNullOrWhiteSpace(tweak.RegistryKey))
            return false;
        try
        {
            var current = _registry.Read(tweak.RegistryPath, tweak.RegistryKey);
            return RegistryValueCodec.Matches(current, tweak.ValueKind, tweak.EnabledValue);
        }
        catch
        {
            return false;
        }
    }

    private static void ValidateTweak(TweakItem tweak)
    {
        if (string.IsNullOrWhiteSpace(tweak.RegistryPath) || string.IsNullOrWhiteSpace(tweak.RegistryKey))
            throw new InvalidOperationException("Не задан путь или имя параметра реестра.");
        if (tweak.EnabledValue is null)
            throw new InvalidOperationException("Не задано значение включаемого параметра.");
    }
}
