using Microsoft.Win32;
using SonicBoost.Core.Backup;
using System.Runtime.Versioning;

namespace SonicBoost.Core.Gaming;

public sealed record StartupEntry(string Name, string Command, string RegistryPath, string Scope)
{
    public bool IsSelected { get; set; }
    public string Recommendation => StartupRecommendations.For(Command);
}

public static class StartupRecommendations
{
    public static string For(string command)
    {
        var value = command.ToLowerInvariant();
        if (value.Contains("onedrive", StringComparison.Ordinal))
            return "Синхронизация облака в фоне. Если OneDrive не нужен прямо сейчас — можно отключить автозапуск.";
        if (value.Contains("steam", StringComparison.Ordinal) || value.Contains("epicgames", StringComparison.Ordinal) ||
            value.Contains("riotclient", StringComparison.Ordinal) || value.Contains("battle.net", StringComparison.Ordinal))
            return "Игровой лаунчер. Можно отключить автозапуск и запускать вручную перед игрой.";
        if (value.Contains("discord", StringComparison.Ordinal))
            return "Мессенджер и оверлей. Во время игры не обязателен, если вы им не пользуетесь.";
        if (value.Contains("spotify", StringComparison.Ordinal))
            return "Музыкальный клиент. Обычно не нужен при входе в Windows.";
        if (value.Contains("teams", StringComparison.Ordinal) || value.Contains("telegram", StringComparison.Ordinal) ||
            value.Contains("whatsapp", StringComparison.Ordinal))
            return "Коммуникационное приложение. Можно запускать вручную; не отключайте, если ждёте срочные сообщения.";
        return "Неизвестная программа: проверьте путь и издателя. Отключайте только если уверены, что автозапуск не нужен.";
    }
}

[SupportedOSPlatform("windows")]
public sealed class StartupNoiseService
{
    private static readonly string[] RunLocations =
    [
        @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKCU\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\Software\Microsoft\Windows\CurrentVersion\Run",
        @"HKLM\Software\Wow6432Node\Microsoft\Windows\CurrentVersion\Run"
    ];

    private readonly BackupService _backup;
    private readonly IRegistryValueStore _registry;

    public StartupNoiseService(BackupService backup, IRegistryValueStore registry)
    {
        _backup = backup;
        _registry = registry;
    }

    public List<StartupEntry> GetEntries()
    {
        var entries = new List<StartupEntry>();
        foreach (var location in RunLocations)
        {
            try
            {
                var (root, subKey) = OpenPath(location);
                using var key = root.OpenSubKey(subKey, writable: false);
                if (key is null)
                    continue;
                var scope = location.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase) ? "Все пользователи" : "Текущий пользователь";
                foreach (var name in key.GetValueNames())
                {
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    var command = key.GetValue(name, "", RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
                    if (string.IsNullOrWhiteSpace(command))
                        continue;
                    entries.Add(new StartupEntry(name, command, location, scope));
                }
            }
            catch
            {
                // Нет прав на чтение отдельной ветки — остальные всё равно покажем.
            }
        }
        return entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Отключает только запись из разрешённых Run-веток, предварительно сохранив её значение.</summary>
    public bool Disable(StartupEntry entry)
    {
        if (!RunLocations.Contains(entry.RegistryPath, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("Запись не принадлежит поддерживаемой ветке автозагрузки.", nameof(entry));
        if (string.IsNullOrWhiteSpace(entry.Name))
            throw new ArgumentException("Пустое имя записи автозагрузки.", nameof(entry));

        var current = _registry.Read(entry.RegistryPath, entry.Name);
        if (!current.Exists)
            return false;
        _backup.BackupRegistryValueForDeletion(entry.RegistryPath, entry.Name);
        try
        {
            _registry.DeleteValue(entry.RegistryPath, entry.Name);
        }
        catch
        {
            _backup.RefreshRegistryAppliedValue(entry.RegistryPath, entry.Name);
            throw;
        }
        var after = _registry.Read(entry.RegistryPath, entry.Name);
        if (after.Exists)
        {
            _backup.RefreshRegistryAppliedValue(entry.RegistryPath, entry.Name);
            return false;
        }
        return true;
    }

    private static (RegistryKey Root, string SubKey) OpenPath(string path)
    {
        var split = path.IndexOf('\\');
        if (split <= 0)
            throw new ArgumentException("Некорректный путь реестра.", nameof(path));
        var prefix = path[..split];
        var sub = path[(split + 1)..];
        return prefix.ToUpperInvariant() switch
        {
            "HKCU" or "HKEY_CURRENT_USER" => (Registry.CurrentUser, sub),
            "HKLM" or "HKEY_LOCAL_MACHINE" => (Registry.LocalMachine, sub),
            _ => throw new ArgumentException("Неподдерживаемый корень реестра.", nameof(path))
        };
    }
}
