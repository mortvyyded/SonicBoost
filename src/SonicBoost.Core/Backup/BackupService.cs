using Microsoft.Win32;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SonicBoost.Core.Backup;

/// <summary>
/// Хранит исходное (до вмешательства SonicBoost) состояние всех изменённых
/// параметров реестра и служб. Store переживает перезапуск приложения:
/// каждая запись немедленно сбрасывается в state.json, поэтому откат
/// возможен и в следующей сессии.
/// </summary>
[SupportedOSPlatform("windows")]
public class BackupService
{
    private static readonly string BackupDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SonicBoost", "Backups");

    private static readonly string StateFile = Path.Combine(BackupDir, "state.json");

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly object _gate = new();
    private Dictionary<string, BackupEntry> _entries = new();

    public string BackupDirectory => BackupDir;
    public string StateFilePath => StateFile;

    public BackupService()
    {
        Directory.CreateDirectory(BackupDir);
        LoadFromDisk();
    }

    public int BackupCount
    {
        get { lock (_gate) return _entries.Count; }
    }

    public DateTime? OldestChangeUtc
    {
        get
        {
            lock (_gate)
                return _entries.Count == 0 ? null : _entries.Values.Min(e => e.Timestamp);
        }
    }

    /// <summary>
    /// Запоминает текущее значение параметра. Уже запомненное значение
    /// НЕ перезаписывается — иначе после второго применения твика в бэкапе
    /// оказалось бы уже пропатченное значение, и откат стал бы бессмысленным.
    /// </summary>
    public void BackupRegistryValue(string path, string key)
    {
        var id = $"REG:{path}\\{key}";

        lock (_gate)
        {
            if (_entries.ContainsKey(id)) return;
        }

        string? serialized = null;
        var kind = RegistryValueKind.DWord;
        var existed = false;

        try
        {
            using var regKey = OpenRegistryKey(path, false);
            if (regKey != null)
            {
                var value = regKey.GetValue(key);
                if (value != null)
                {
                    kind = regKey.GetValueKind(key);
                    serialized = Serialize(value, kind);
                    existed = serialized != null;
                }
            }
        }
        catch
        {
            // Нет доступа к ключу — фиксируем как "значения не было",
            // откат тогда просто удалит созданный нами параметр.
        }

        var entry = new BackupEntry
        {
            Kind = EntryKind.Registry,
            RegistryPath = path,
            RegistryKey = key,
            OriginalValue = serialized,
            ValueKind = kind,
            Existed = existed,
            Timestamp = DateTime.UtcNow
        };

        lock (_gate)
        {
            if (_entries.ContainsKey(id)) return;
            _entries[id] = entry;
        }

        Flush();
    }

    public void BackupServiceState(string serviceName, string startupType)
    {
        var id = $"SERVICE:{serviceName}";

        lock (_gate)
        {
            if (_entries.ContainsKey(id)) return;
            _entries[id] = new BackupEntry
            {
                Kind = EntryKind.Service,
                ServiceName = serviceName,
                OriginalStartupType = startupType,
                Existed = true,
                Timestamp = DateTime.UtcNow
            };
        }

        Flush();
    }

    /// <summary>
    /// Исходный тип запуска службы, если он был записан (в этой сессии
    /// или в любой предыдущей). null — если про службу мы ничего не знаем.
    /// </summary>
    public string? GetOriginalStartupType(string serviceName)
    {
        lock (_gate)
            return _entries.TryGetValue($"SERVICE:{serviceName}", out var e)
                ? e.OriginalStartupType
                : null;
    }

    /// <summary>
    /// Возвращает всё обратно. Продолжает работу при ошибке отдельной записи,
    /// собирая её в отчёт, и удаляет из store только то, что реально откатилось.
    /// </summary>
    public RestoreReport RestoreAll()
    {
        List<KeyValuePair<string, BackupEntry>> snapshot;
        lock (_gate) snapshot = _entries.ToList();

        var report = new RestoreReport();
        var restoredIds = new List<string>();

        foreach (var (id, entry) in snapshot)
        {
            try
            {
                if (entry.Kind == EntryKind.Registry)
                    RestoreRegistryValue(entry);
                else
                    RestoreServiceState(entry);

                report.Restored++;
                restoredIds.Add(id);
            }
            catch (Exception ex)
            {
                report.Failed++;
                report.Errors.Add($"{Describe(entry)}: {ex.Message}");
            }
        }

        lock (_gate)
        {
            foreach (var id in restoredIds) _entries.Remove(id);
        }

        Flush();
        return report;
    }

    /// <summary>
    /// Экспортирует .reg-файл, возвращающий реестр к исходному состоянию.
    /// Двойной клик по файлу — путь отката без самого приложения.
    /// </summary>
    public string ExportRestoreReg()
    {
        List<BackupEntry> regEntries;
        lock (_gate)
            regEntries = _entries.Values
                .Where(e => e.Kind == EntryKind.Registry)
                .OrderBy(e => e.RegistryPath, StringComparer.OrdinalIgnoreCase)
                .ToList();

        var path = Path.Combine(BackupDir, $"restore_{DateTime.Now:yyyyMMdd_HHmmss}.reg");
        var sb = new StringBuilder();
        sb.AppendLine("Windows Registry Editor Version 5.00");
        sb.AppendLine();
        sb.AppendLine("; Восстановление значений, изменённых SonicBoost.");
        sb.AppendLine("; Запись вида \"Параметр\"=- означает, что до SonicBoost параметра не существовало.");
        sb.AppendLine();

        foreach (var group in regEntries.GroupBy(e => e.RegistryPath!, StringComparer.OrdinalIgnoreCase))
        {
            sb.AppendLine($"[{ToRegRoot(group.Key)}]");
            foreach (var entry in group)
            {
                var name = EscapeRegString(entry.RegistryKey ?? "");
                if (!entry.Existed || entry.OriginalValue == null)
                    sb.AppendLine($"\"{name}\"=-");
                else
                    sb.AppendLine($"\"{name}\"={ToRegLiteral(entry.OriginalValue, entry.ValueKind)}");
            }
            sb.AppendLine();
        }

        // .reg-файлы regedit читает в UTF-16LE с BOM.
        File.WriteAllText(path, sb.ToString(), new UnicodeEncoding(false, true));
        return path;
    }

    /// <summary>Службы нельзя описать в .reg — для них отдаём .bat со sc config.</summary>
    public string? ExportRestoreServicesScript()
    {
        List<BackupEntry> svcEntries;
        lock (_gate)
            svcEntries = _entries.Values.Where(e => e.Kind == EntryKind.Service).ToList();

        if (svcEntries.Count == 0) return null;

        var path = Path.Combine(BackupDir, $"restore_services_{DateTime.Now:yyyyMMdd_HHmmss}.bat");
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 > nul");
        sb.AppendLine("rem Восстановление типа запуска служб, изменённых SonicBoost.");
        sb.AppendLine("rem Запускать от имени администратора.");
        foreach (var e in svcEntries)
            sb.AppendLine($"sc config \"{e.ServiceName}\" start= {ToScStartMode(e.OriginalStartupType)}");
        sb.AppendLine("pause");

        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    private void LoadFromDisk()
    {
        try
        {
            if (!File.Exists(StateFile)) return;
            var json = File.ReadAllText(StateFile);
            var loaded = JsonSerializer.Deserialize<Dictionary<string, BackupEntry>>(json, JsonOpts);
            if (loaded != null) _entries = loaded;
        }
        catch
        {
            // Битый state.json не должен мешать запуску: отодвигаем его
            // в сторону, чтобы не потерять и не переиспользовать.
            try { File.Move(StateFile, StateFile + ".broken", true); } catch { }
            _entries = new();
        }
    }

    private void Flush()
    {
        try
        {
            string json;
            lock (_gate) json = JsonSerializer.Serialize(_entries, JsonOpts);

            var tmp = StateFile + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, StateFile, true);
        }
        catch
        {
            // Потеря сброса на диск не должна ломать применение твика:
            // in-memory состояние всё ещё позволяет откат в этой сессии.
        }
    }

    private static void RestoreRegistryValue(BackupEntry entry)
    {
        using var key = OpenRegistryKey(entry.RegistryPath!, true)
            ?? throw new InvalidOperationException("ключ реестра недоступен для записи");

        if (!entry.Existed || entry.OriginalValue == null)
        {
            key.DeleteValue(entry.RegistryKey!, false);
            return;
        }

        var value = Deserialize(entry.OriginalValue, entry.ValueKind)
            ?? throw new InvalidOperationException("не удалось разобрать сохранённое значение");
        key.SetValue(entry.RegistryKey!, value, entry.ValueKind);
    }

    private static void RestoreServiceState(BackupEntry entry)
    {
        if (string.IsNullOrEmpty(entry.ServiceName))
            throw new InvalidOperationException("пустое имя службы");

        var startMode = ToScStartMode(entry.OriginalStartupType);

        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "sc.exe",
            Arguments = $"config \"{entry.ServiceName}\" start= {startMode}",
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("не удалось запустить sc.exe");

        process.WaitForExit(10000);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"sc.exe вернул код {process.ExitCode}");
    }

    internal static string ToScStartMode(string? startupType) => startupType switch
    {
        "Automatic" => "auto",
        "Boot" => "boot",
        "System" => "system",
        "Manual" => "demand",
        "Disabled" => "disabled",
        _ => "demand"
    };

    private static string Describe(BackupEntry e) =>
        e.Kind == EntryKind.Registry
            ? $"{e.RegistryPath}\\{e.RegistryKey}"
            : $"служба {e.ServiceName}";

    private static RegistryKey? OpenRegistryKey(string path, bool writable)
    {
        if (path.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase))
            return Registry.LocalMachine.OpenSubKey(path[5..], writable);
        if (path.StartsWith("HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase))
            return Registry.LocalMachine.OpenSubKey(path[19..], writable);
        if (path.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase))
            return Registry.CurrentUser.OpenSubKey(path[5..], writable);
        if (path.StartsWith("HKEY_CURRENT_USER\\", StringComparison.OrdinalIgnoreCase))
            return Registry.CurrentUser.OpenSubKey(path[18..], writable);
        return null;
    }

    private static string ToRegRoot(string path)
    {
        if (path.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase))
            return "HKEY_LOCAL_MACHINE\\" + path[5..];
        if (path.StartsWith("HKCU\\", StringComparison.OrdinalIgnoreCase))
            return "HKEY_CURRENT_USER\\" + path[5..];
        return path;
    }

    // --- (де)сериализация значений реестра ------------------------------

    private static string? Serialize(object value, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => Convert.ToInt32(value).ToString(),
        RegistryValueKind.QWord => Convert.ToInt64(value).ToString(),
        RegistryValueKind.String or RegistryValueKind.ExpandString => value.ToString(),
        RegistryValueKind.Binary => Convert.ToBase64String((byte[])value),
        RegistryValueKind.MultiString => string.Join("\0", (string[])value),
        _ => null
    };

    private static object? Deserialize(string raw, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => int.Parse(raw),
        RegistryValueKind.QWord => long.Parse(raw),
        RegistryValueKind.String or RegistryValueKind.ExpandString => raw,
        RegistryValueKind.Binary => Convert.FromBase64String(raw),
        RegistryValueKind.MultiString => raw.Split('\0'),
        _ => null
    };

    private static string EscapeRegString(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string ToRegLiteral(string raw, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.DWord => $"dword:{unchecked((uint)int.Parse(raw)):x8}",
        RegistryValueKind.QWord => "hex(b):" + ToHexBytes(BitConverter.GetBytes(long.Parse(raw))),
        RegistryValueKind.String => $"\"{EscapeRegString(raw)}\"",
        RegistryValueKind.ExpandString => "hex(2):" + ToHexBytes(Encoding.Unicode.GetBytes(raw + "\0")),
        RegistryValueKind.Binary => "hex:" + ToHexBytes(Convert.FromBase64String(raw)),
        RegistryValueKind.MultiString => "hex(7):" + ToHexBytes(Encoding.Unicode.GetBytes(raw + "\0\0")),
        _ => $"\"{EscapeRegString(raw)}\""
    };

    private static string ToHexBytes(byte[] bytes) =>
        string.Join(",", bytes.Select(b => b.ToString("x2")));

    internal enum EntryKind
    {
        Registry,
        Service
    }

    internal class BackupEntry
    {
        public EntryKind Kind { get; set; }
        public string? RegistryPath { get; set; }
        public string? RegistryKey { get; set; }

        /// <summary>Исходное значение в текстовом виде — чтобы JSON выживал round-trip.</summary>
        public string? OriginalValue { get; set; }

        public RegistryValueKind ValueKind { get; set; }
        public string? ServiceName { get; set; }
        public string? OriginalStartupType { get; set; }
        public bool Existed { get; set; }
        public DateTime Timestamp { get; set; }
    }
}

public class RestoreReport
{
    public int Restored { get; set; }
    public int Failed { get; set; }
    public List<string> Errors { get; } = [];
}
