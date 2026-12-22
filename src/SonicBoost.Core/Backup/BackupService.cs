using Microsoft.Win32;
using SonicBoost.Core.Infrastructure;
using SonicBoost.Core.Power;
using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using System.Text.Json;

namespace SonicBoost.Core.Backup;

public sealed class BackupConflictException : InvalidOperationException
{
    public BackupConflictException(string message) : base(message) { }
}

public sealed class BackupStorageException : IOException
{
    public BackupStorageException(string message, Exception inner) : base(message, inner) { }
}

public enum RestoreStatus
{
    Restored,
    AlreadyOriginal,
    Conflict,
    Failed,
    NoBackup
}

public sealed record RestoreStepResult(RestoreStatus Status, string Message);

/// <summary>
/// Хранит снимки исходного состояния перед изменениями Windows и умеет вернуть их.
/// Состояние лежит в защищённом каталоге ProgramData, запись атомарная. При
/// повреждённом файле состояния сервис переходит в fail-closed и не делает новых правок.
/// </summary>
public sealed class BackupService
{
    public const int CurrentSchemaVersion = 2;
    public const string HostsEntryId = "FILE:hosts";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly IRegistryValueStore _registry;
    private Dictionary<string, BackupEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    public string BackupDirectory { get; }
    public string StateFilePath => Path.Combine(BackupDirectory, "state.json");
    public bool IsHealthy { get; private set; } = true;
    public string? StateError { get; private set; }
    public int BackupCount => _entries.Count;
    public DateTime? OldestChangeUtc => _entries.Count == 0
        ? null
        : _entries.Values.Min(e => e.Timestamp.ToUniversalTime());

    public BackupService()
        : this(AppPaths.BackupDirectory, new WindowsRegistryValueStore(), AppPaths.LegacyBackupDirectory, secureDirectory: true)
    {
    }

    public static BackupService OpenAt(string backupDirectory, IRegistryValueStore registry, string? legacyDirectory = null, bool applyAcl = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        ArgumentNullException.ThrowIfNull(registry);
        return new BackupService(Path.GetFullPath(backupDirectory), registry, legacyDirectory, applyAcl);
    }

    private BackupService(string backupDirectory, IRegistryValueStore registry, string? legacyDirectory, bool secureDirectory)
    {
        BackupDirectory = backupDirectory;
        _registry = registry;
        try
        {
            if (secureDirectory)
                EnsureSecureDirectory(backupDirectory);
            else
                Directory.CreateDirectory(backupDirectory);

            MigrateLegacyState(legacyDirectory);
            LoadFromDisk();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            IsHealthy = false;
            StateError = $"Не удалось безопасно прочитать резервные копии: {ex.Message}";
        }
    }

    public void BackupRegistryValue(string path, string key, RegistryValueKind kind, object appliedValue)
    {
        EnsureHealthy();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(appliedValue);

        var id = RegistryId(path, key);
        var current = _registry.Read(path, key);
        var applied = RegistryValueCodec.Encode(appliedValue, kind);

        if (_entries.TryGetValue(id, out var existing))
        {
            if (existing.Kind != EntryKind.Registry)
                throw new BackupConflictException($"Запись {id} уже занята другим типом резервной копии.");

            var original = GetOriginalSnapshot(existing);
            if (SnapshotsEqual(current, original) || MatchesApplied(existing, current))
            {
                PersistMutation(() =>
                {
                    existing.AppliedValue = applied;
                    existing.AppliedKind = kind;
                    existing.AppliedExisted = true;
                    existing.Timestamp = DateTime.UtcNow;
                });
                return;
            }

            throw new BackupConflictException(
                $"Значение {path}\\{key} изменилось внешним образом. SonicBoost не применяет правку, " +
                "чтобы не потерять исходное состояние и не перезаписать чужие изменения.");
        }

        var entry = new BackupEntry
        {
            Kind = EntryKind.Registry,
            RegistryPath = path,
            RegistryKey = key,
            Existed = current.Exists,
            ValueKind = current.Exists ? current.Kind : kind,
            OriginalValue = current.Exists ? RegistryValueCodec.Encode(current.Value, current.Kind) : null,
            AppliedValue = applied,
            AppliedKind = kind,
            AppliedExisted = true,
            Timestamp = DateTime.UtcNow
        };

        PersistMutation(() => _entries[id] = entry);
    }

    /// <summary>
    /// Некоторые системные утилиты (например, netsh) сами формируют итоговое значение.
    /// Фиксируем фактическое состояние после успешного вызова, чтобы откат сверял его,
    /// а не нашу догадку о формате.
    /// </summary>
    public void RefreshRegistryAppliedValue(string path, string key)
    {
        EnsureHealthy();
        var id = RegistryId(path, key);
        if (!_entries.TryGetValue(id, out var entry) || entry.Kind != EntryKind.Registry)
            return;

        var current = _registry.Read(path, key);
        var original = GetOriginalSnapshot(entry);
        if (SnapshotsEqual(current, original))
        {
            RemoveEntry(id, entry);
            return;
        }

        PersistMutation(() =>
        {
            entry.AppliedExisted = current.Exists;
            entry.AppliedValue = current.Exists ? RegistryValueCodec.Encode(current.Value, current.Kind) : null;
            entry.AppliedKind = current.Exists ? current.Kind : RegistryValueKind.Unknown;
        });
    }

    /// <summary>
    /// Фиксирует исходное значение перед тем, как SonicBoost удалит его
    /// (например, запись автозагрузки). Состояние «после правки» — значение
    /// отсутствует; откат восстанавливает исходный тип и данные.
    /// </summary>
    public void BackupRegistryValueForDeletion(string path, string key)
    {
        EnsureHealthy();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var id = RegistryId(path, key);
        var current = _registry.Read(path, key);
        if (_entries.TryGetValue(id, out var existing))
        {
            if (existing.Kind != EntryKind.Registry)
                throw new BackupConflictException($"Запись {id} уже занята другим типом резервной копии.");

            var original = GetOriginalSnapshot(existing);
            if (!SnapshotsEqual(current, original) && !MatchesApplied(existing, current))
                throw new BackupConflictException(
                    $"Значение {path}\\{key} изменилось внешним образом. Удаление отменено, чтобы не потерять чужие изменения.");

            PersistMutation(() =>
            {
                existing.AppliedExisted = false;
                existing.AppliedValue = null;
                existing.AppliedKind = RegistryValueKind.Unknown;
                existing.Timestamp = DateTime.UtcNow;
            });
            return;
        }

        if (!current.Exists)
            throw new InvalidOperationException($"Значение {path}\\{key} не существует — удалять нечего.");

        var entry = new BackupEntry
        {
            Kind = EntryKind.Registry,
            RegistryPath = path,
            RegistryKey = key,
            Existed = true,
            ValueKind = current.Kind,
            OriginalValue = RegistryValueCodec.Encode(current.Value, current.Kind),
            AppliedExisted = false,
            AppliedValue = null,
            AppliedKind = RegistryValueKind.Unknown,
            Timestamp = DateTime.UtcNow
        };
        PersistMutation(() => _entries[id] = entry);
    }

    public RestoreStepResult RevertRegistryValue(string path, string key)
    {
        EnsureHealthy();
        var id = RegistryId(path, key);
        if (!_entries.TryGetValue(id, out var entry))
            return new RestoreStepResult(RestoreStatus.NoBackup, "Для этого значения нет резервной копии SonicBoost.");
        return RestoreRegistryEntry(id, entry);
    }

    public void BackupServiceState(string serviceName, string startupType)
        => PrepareServiceChange(serviceName, startupType, "Disabled");

    public void PrepareServiceChange(string serviceName, string originalStartupType, string appliedStartupType)
    {
        EnsureHealthy();
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceName);
        var id = ServiceId(serviceName);
        if (_entries.TryGetValue(id, out var existing))
        {
            if (existing.Kind != EntryKind.Service || !string.Equals(existing.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase))
                throw new BackupConflictException($"Запись {id} уже занята другим типом резервной копии.");
            if (!string.Equals(existing.OriginalStartupType, originalStartupType, StringComparison.OrdinalIgnoreCase))
                throw new BackupConflictException(
                    $"Тип запуска службы {serviceName} отличается от исходного, сохранённого SonicBoost. Изменение отменено.");

            PersistMutation(() =>
            {
                existing.AppliedStartupType = appliedStartupType;
                existing.Timestamp = DateTime.UtcNow;
            });
            return;
        }

        var entry = new BackupEntry
        {
            Kind = EntryKind.Service,
            ServiceName = serviceName,
            OriginalStartupType = originalStartupType,
            AppliedStartupType = appliedStartupType,
            Existed = true,
            Timestamp = DateTime.UtcNow
        };
        PersistMutation(() => _entries[id] = entry);
    }

    public string? GetOriginalStartupType(string serviceName)
        => _entries.TryGetValue(ServiceId(serviceName), out var entry) ? entry.OriginalStartupType : null;

    public RestoreStepResult RevertService(string serviceName)
    {
        EnsureHealthy();
        var id = ServiceId(serviceName);
        if (!_entries.TryGetValue(id, out var entry))
            return new RestoreStepResult(RestoreStatus.NoBackup, $"Для службы {serviceName} нет резервной копии SonicBoost.");
        return RestoreServiceEntry(id, entry);
    }

    public void PrepareHostsChange(string filePath, byte[] originalBytes, byte[] appliedBytes)
    {
        EnsureHealthy();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(originalBytes);
        ArgumentNullException.ThrowIfNull(appliedBytes);

        var original = Convert.ToBase64String(originalBytes);
        var applied = Convert.ToBase64String(appliedBytes);
        if (_entries.TryGetValue(HostsEntryId, out var existing))
        {
            if (existing.Kind != EntryKind.Hosts)
                throw new BackupConflictException("Запись hosts уже занята другим типом резервной копии.");
            var currentBytes = File.Exists(existing.FilePath ?? filePath)
                ? File.ReadAllBytes(existing.FilePath ?? filePath)
                : [];
            bool currentOriginal = currentBytes.AsSpan().SequenceEqual(Convert.FromBase64String(existing.OriginalValue ?? ""));
            bool currentApplied = existing.AppliedValue is not null &&
                                  currentBytes.AsSpan().SequenceEqual(Convert.FromBase64String(existing.AppliedValue));
            if (!currentOriginal && !currentApplied)
                throw new BackupConflictException(
                    "Файл hosts изменился внешним образом после правки SonicBoost. Блокировка не применена, чтобы не перезаписать изменения.");

            PersistMutation(() =>
            {
                existing.FilePath = filePath;
                existing.AppliedValue = applied;
                existing.Timestamp = DateTime.UtcNow;
            });
            return;
        }

        var entry = new BackupEntry
        {
            Kind = EntryKind.Hosts,
            FilePath = filePath,
            Existed = true,
            OriginalValue = original,
            AppliedValue = applied,
            Timestamp = DateTime.UtcNow
        };
        PersistMutation(() => _entries[HostsEntryId] = entry);
    }

    public bool HasHostsBackup => _entries.ContainsKey(HostsEntryId);

    public void BackupPowerPlan(string originalGuid, string appliedGuid)
    {
        EnsureHealthy();
        if (!Guid.TryParse(originalGuid, out _) || !Guid.TryParse(appliedGuid, out _))
            throw new ArgumentException("Некорректный GUID схемы электропитания.");
        const string id = "POWER_PLAN";
        var current = PowerApi.GetActiveScheme()?.ToString();
        if (_entries.TryGetValue(id, out var existing))
        {
            if (existing.Kind != EntryKind.PowerPlan)
                throw new BackupConflictException("Запись POWER_PLAN уже занята другим типом резервной копии.");
            if (!string.Equals(current, existing.OriginalValue, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(current, existing.AppliedValue, StringComparison.OrdinalIgnoreCase))
                throw new BackupConflictException(
                    "Активный план электропитания изменён внешним образом после правки SonicBoost. Изменение отменено, чтобы не потерять исходный план.");

            PersistMutation(() =>
            {
                existing.AppliedValue = appliedGuid;
                existing.Timestamp = DateTime.UtcNow;
            });
            return;
        }

        var entry = new BackupEntry
        {
            Kind = EntryKind.PowerPlan,
            OriginalValue = originalGuid,
            AppliedValue = appliedGuid,
            Existed = true,
            Timestamp = DateTime.UtcNow
        };
        PersistMutation(() => _entries[id] = entry);
    }

    public RestoreStepResult RevertPowerPlan()
    {
        EnsureHealthy();
        if (!_entries.TryGetValue("POWER_PLAN", out var entry))
            return new RestoreStepResult(RestoreStatus.NoBackup, "Для плана электропитания нет резервной копии SonicBoost.");
        return RestorePowerPlanEntry("POWER_PLAN", entry);
    }

    public RestoreStepResult RevertHosts()
    {
        EnsureHealthy();
        if (!_entries.TryGetValue(HostsEntryId, out var entry))
            return new RestoreStepResult(RestoreStatus.NoBackup, "Для файла hosts нет резервной копии SonicBoost.");
        return RestoreHostsEntry(entry);
    }

    public RestoreReport RestoreAll()
    {
        EnsureHealthy();
        var report = new RestoreReport();
        foreach (var (id, entry) in _entries.ToList())
        {
            RestoreStepResult result;
            try
            {
                result = entry.Kind switch
                {
                    EntryKind.Registry => RestoreRegistryEntry(id, entry),
                    EntryKind.Service => RestoreServiceEntry(id, entry),
                    EntryKind.Hosts => RestoreHostsEntry(entry),
                    EntryKind.PowerPlan => RestorePowerPlanEntry(id, entry),
                    _ => new RestoreStepResult(RestoreStatus.Failed, $"Неизвестный тип резервной копии: {entry.Kind}.")
                };
            }
            catch (Exception ex)
            {
                result = new RestoreStepResult(RestoreStatus.Failed, ex.Message);
            }

            switch (result.Status)
            {
                case RestoreStatus.Restored:
                    report.Restored++;
                    break;
                case RestoreStatus.AlreadyOriginal:
                    report.AlreadyOriginal++;
                    break;
                case RestoreStatus.Conflict:
                    report.Conflicts++;
                    report.Errors.Add(result.Message);
                    break;
                default:
                    report.Failed++;
                    report.Errors.Add(result.Message);
                    break;
            }
        }
        return report;
    }

    private RestoreStepResult RestoreRegistryEntry(string id, BackupEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.RegistryPath) || string.IsNullOrWhiteSpace(entry.RegistryKey))
            return new RestoreStepResult(RestoreStatus.Failed, $"Повреждена запись резервной копии {id}: не указан путь реестра.");

        var path = entry.RegistryPath;
        var key = entry.RegistryKey;
        var current = _registry.Read(path, key);
        var original = GetOriginalSnapshot(entry);
        if (SnapshotsEqual(current, original))
        {
            RemoveEntry(id, entry);
            return new RestoreStepResult(RestoreStatus.AlreadyOriginal, $"{path}\\{key}: уже в исходном состоянии.");
        }

        if (!MatchesApplied(entry, current))
            return new RestoreStepResult(RestoreStatus.Conflict,
                $"{path}\\{key}: значение изменилось внешним образом — автоматический откат остановлен.");

        if (entry.Existed)
        {
            var originalValue = RegistryValueCodec.Decode(entry.ValueKind, entry.OriginalValue);
            _registry.Write(path, key, entry.ValueKind, originalValue);
        }
        else
        {
            _registry.DeleteValue(path, key);
        }

        var after = _registry.Read(path, key);
        if (!SnapshotsEqual(after, original))
            return new RestoreStepResult(RestoreStatus.Failed, $"{path}\\{key}: не удалось подтвердить восстановление значения.");

        RemoveEntry(id, entry);
        return new RestoreStepResult(RestoreStatus.Restored, $"{path}\\{key}: исходное значение восстановлено.");
    }

    private RestoreStepResult RestoreServiceEntry(string id, BackupEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.ServiceName) || string.IsNullOrWhiteSpace(entry.OriginalStartupType))
            return new RestoreStepResult(RestoreStatus.Failed, $"Повреждена запись службы {id}.");

        var current = ReadServiceStartup(entry.ServiceName);
        if (current is null)
            return new RestoreStepResult(RestoreStatus.Failed, $"Служба {entry.ServiceName} не найдена.");
        if (string.Equals(current, entry.OriginalStartupType, StringComparison.OrdinalIgnoreCase))
        {
            RemoveEntry(id, entry);
            return new RestoreStepResult(RestoreStatus.AlreadyOriginal, $"Служба {entry.ServiceName}: уже в исходном состоянии.");
        }
        if (entry.AppliedStartupType is null || !string.Equals(current, entry.AppliedStartupType, StringComparison.OrdinalIgnoreCase))
            return new RestoreStepResult(RestoreStatus.Conflict,
                $"Служба {entry.ServiceName}: тип запуска изменён внешним образом — автоматический откат остановлен.");

        var mode = ToScStartMode(entry.OriginalStartupType);
        var result = ProcessRunner.RunAsync(
            "sc.exe",
            new[] { "config", entry.ServiceName, "start=", mode },
            TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
        if (!result.Succeeded)
            return new RestoreStepResult(RestoreStatus.Failed,
                $"Служба {entry.ServiceName}: sc.exe не восстановил тип запуска (код {result.ExitCode}).");

        var after = ReadServiceStartup(entry.ServiceName);
        if (!string.Equals(after, entry.OriginalStartupType, StringComparison.OrdinalIgnoreCase))
            return new RestoreStepResult(RestoreStatus.Failed, $"Служба {entry.ServiceName}: тип запуска не подтверждён после восстановления.");
        RemoveEntry(id, entry);
        return new RestoreStepResult(RestoreStatus.Restored, $"Служба {entry.ServiceName}: исходный тип запуска восстановлен.");
    }

    private RestoreStepResult RestoreHostsEntry(BackupEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.FilePath) || entry.OriginalValue is null)
            return new RestoreStepResult(RestoreStatus.Failed, "Повреждена резервная копия файла hosts.");
        if (!File.Exists(entry.FilePath))
            return new RestoreStepResult(RestoreStatus.Conflict, "Файл hosts отсутствует — автоматическое восстановление остановлено.");

        var current = File.ReadAllBytes(entry.FilePath);
        var original = Convert.FromBase64String(entry.OriginalValue);
        if (current.AsSpan().SequenceEqual(original))
        {
            RemoveEntry(HostsEntryId, entry);
            return new RestoreStepResult(RestoreStatus.AlreadyOriginal, "hosts: уже в исходном состоянии.");
        }
        if (entry.AppliedValue is null || !current.AsSpan().SequenceEqual(Convert.FromBase64String(entry.AppliedValue)))
            return new RestoreStepResult(RestoreStatus.Conflict,
                "hosts: файл изменён внешним образом после правки SonicBoost — автоматическое восстановление остановлено.");

        WriteBytesAtomically(entry.FilePath, original);
        if (!File.ReadAllBytes(entry.FilePath).AsSpan().SequenceEqual(original))
            return new RestoreStepResult(RestoreStatus.Failed, "hosts: не удалось подтвердить восстановление файла.");
        RemoveEntry(HostsEntryId, entry);
        return new RestoreStepResult(RestoreStatus.Restored, "hosts: исходное содержимое восстановлено.");
    }

    private RestoreStepResult RestorePowerPlanEntry(string id, BackupEntry entry)
    {
        if (!Guid.TryParse(entry.OriginalValue, out var original))
            return new RestoreStepResult(RestoreStatus.Failed, "Повреждена резервная копия плана электропитания.");
        var current = PowerApi.GetActiveScheme();
        if (current is null)
            return new RestoreStepResult(RestoreStatus.Failed, "Не удалось определить активный план электропитания.");
        if (current.Value == original)
        {
            RemoveEntry(id, entry);
            return new RestoreStepResult(RestoreStatus.AlreadyOriginal, "План электропитания: уже исходный.");
        }
        if (!Guid.TryParse(entry.AppliedValue, out var applied) || current.Value != applied)
            return new RestoreStepResult(RestoreStatus.Conflict,
                "План электропитания изменён внешним образом после правки SonicBoost — автоматический откат остановлен.");
        PowerApi.SetActiveScheme(original);
        if (PowerApi.GetActiveScheme() != original)
            return new RestoreStepResult(RestoreStatus.Failed, "Не удалось подтвердить возврат исходного плана электропитания.");
        RemoveEntry(id, entry);
        return new RestoreStepResult(RestoreStatus.Restored, "План электропитания: исходный план восстановлен.");
    }

    private void RemoveEntry(string id, BackupEntry expected)
    {
        if (!_entries.TryGetValue(id, out var actual) || !ReferenceEquals(actual, expected))
            return;
        PersistMutation(() => _entries.Remove(id));
    }

    public string ExportRestoreReg()
    {
        EnsureHealthy();
        var builder = new StringBuilder();
        builder.AppendLine("Windows Registry Editor Version 5.00");
        var registryEntries = _entries.Values
            .Where(e => e.Kind == EntryKind.Registry && e.RegistryPath is not null && e.RegistryKey is not null)
            .GroupBy(e => e.RegistryPath!, StringComparer.OrdinalIgnoreCase);
        foreach (var group in registryEntries)
        {
            builder.AppendLine();
            builder.Append("[").Append(group.Key).AppendLine("]");
            foreach (var entry in group)
            {
                var name = entry.RegistryKey!.Replace("\\", "\\\\").Replace("\"", "\\\"");
                if (!entry.Existed)
                {
                    builder.Append('"').Append(name).AppendLine("\"=-");
                    continue;
                }
                var value = RegistryValueCodec.Decode(entry.ValueKind, entry.OriginalValue);
                builder.Append('"').Append(name).AppendLine("\"=" + ToRegLiteral(entry.ValueKind, value));
            }
        }
        return builder.ToString();
    }

    public string? ExportRestoreServicesScript()
    {
        EnsureHealthy();
        var services = _entries.Values
            .Where(e => e.Kind == EntryKind.Service && e.ServiceName is not null && e.OriginalStartupType is not null)
            .ToList();
        if (services.Count == 0)
            return null;

        var builder = new StringBuilder();
        builder.AppendLine("@echo off");
        builder.AppendLine("chcp 65001 >nul");
        builder.AppendLine("rem Восстановление типов запуска служб, изменённых SonicBoost.");
        foreach (var entry in services)
        {
            var name = entry.ServiceName!.Replace("\"", "\"\"");
            builder.Append("sc config \"").Append(name).Append("\" start= ").AppendLine(ToScStartMode(entry.OriginalStartupType!));
        }
        builder.AppendLine("pause");
        return builder.ToString();
    }

    public static string ToScStartMode(string? startMode) => startMode?.ToLowerInvariant() switch
    {
        "automatic" or "auto" => "auto",
        "boot" => "boot",
        "system" => "system",
        "manual" or "demand" => "demand",
        "disabled" => "disabled",
        _ => throw new ArgumentException($"Неизвестный тип запуска службы: {startMode ?? "<null>"}.", nameof(startMode))
    };

    private static string? ReadServiceStartup(string serviceName)
    {
        try
        {
            using var controller = new ServiceController(serviceName);
            return controller.StartType.ToString();
        }
        catch
        {
            return null;
        }
    }

    private static string RegistryId(string path, string key) => $"REG:{path}\\{key}";
    private static string ServiceId(string name) => $"SERVICE:{name}";

    private static RegistryValueSnapshot GetOriginalSnapshot(BackupEntry entry)
    {
        if (!entry.Existed)
            return new RegistryValueSnapshot(false, RegistryValueKind.Unknown, null);
        return new RegistryValueSnapshot(true, entry.ValueKind, RegistryValueCodec.Decode(entry.ValueKind, entry.OriginalValue));
    }

    private static bool MatchesApplied(BackupEntry entry, RegistryValueSnapshot current)
    {
        var expectedExists = entry.AppliedExisted ?? entry.AppliedValue is not null;
        if (current.Exists != expectedExists)
            return false;
        if (!expectedExists)
            return true;
        if (entry.AppliedValue is null)
            return false;
        var kind = entry.AppliedKind == RegistryValueKind.Unknown ? entry.ValueKind : entry.AppliedKind;
        var value = RegistryValueCodec.Decode(kind, entry.AppliedValue);
        return RegistryValueCodec.Matches(current, kind, value);
    }

    private static bool SnapshotsEqual(RegistryValueSnapshot left, RegistryValueSnapshot right)
    {
        if (left.Exists != right.Exists)
            return false;
        if (!left.Exists)
            return true;
        try
        {
            return RegistryValueCodec.Encode(left.Value, left.Kind) == RegistryValueCodec.Encode(right.Value, right.Kind);
        }
        catch
        {
            return false;
        }
    }

    private static string ToRegLiteral(RegistryValueKind kind, object value) => kind switch
    {
        RegistryValueKind.DWord => "dword:" + unchecked((uint)(int)value).ToString("x8", CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => "hex(b):" + Convert.ToHexString(BitConverter.GetBytes((long)value)),
        RegistryValueKind.String => "\"" + ((string)value).Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"",
        RegistryValueKind.ExpandString => ToRegHex((string)value),
        RegistryValueKind.Binary => "hex:" + Convert.ToHexString((byte[])value),
        RegistryValueKind.MultiString => ToRegMultiString((string[])value),
        _ => throw new NotSupportedException($"Тип значения реестра {kind} не поддерживается экспортом.")
    };

    private static string ToRegHex(string text)
    {
        var bytes = Encoding.Unicode.GetBytes(text + "\0");
        return "hex(2):" + Convert.ToHexString(bytes);
    }

    private static string ToRegMultiString(string[] values)
    {
        var bytes = new List<byte>();
        foreach (var value in values)
        {
            bytes.AddRange(Encoding.Unicode.GetBytes(value));
            bytes.AddRange(new byte[] { 0, 0 });
        }
        bytes.AddRange(new byte[] { 0, 0 });
        return "hex(7):" + Convert.ToHexString(bytes.ToArray());
    }

    private void EnsureHealthy()
    {
        if (!IsHealthy)
            throw new BackupConflictException(StateError ?? "Хранилище резервных копий недоступно.");
    }

    private void LoadFromDisk()
    {
        if (!File.Exists(StateFilePath))
        {
            _entries = new Dictionary<string, BackupEntry>(StringComparer.OrdinalIgnoreCase);
            return;
        }

        var json = File.ReadAllText(StateFilePath, Encoding.UTF8);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Файл состояния резервных копий должен быть JSON-объектом.");

        Dictionary<string, BackupEntry>? loaded;
        if (document.RootElement.TryGetProperty("Entries", out _))
        {
            var state = JsonSerializer.Deserialize<BackupStateFile>(json, JsonOptions)
                ?? throw new JsonException("Не удалось разобрать файл состояния резервных копий.");
            if (state.SchemaVersion > CurrentSchemaVersion)
                throw new JsonException($"Версия файла состояния {state.SchemaVersion} новее поддерживаемой {CurrentSchemaVersion}.");
            loaded = state.Entries ?? [];
        }
        else
        {
            loaded = JsonSerializer.Deserialize<Dictionary<string, BackupEntry>>(json, JsonOptions) ?? [];
        }
        _entries = new Dictionary<string, BackupEntry>(loaded, StringComparer.OrdinalIgnoreCase);
        IsHealthy = true;
        StateError = null;
    }

    private void MigrateLegacyState(string? legacyDirectory)
    {
        if (File.Exists(StateFilePath) || string.IsNullOrWhiteSpace(legacyDirectory))
            return;
        var legacyState = Path.Combine(legacyDirectory, "state.json");
        if (!File.Exists(legacyState))
            return;
        var temp = StateFilePath + "." + Guid.NewGuid().ToString("N") + ".migrate";
        try
        {
            File.Copy(legacyState, temp, overwrite: false);
            File.Move(temp, StateFilePath, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private void PersistMutation(Action mutation)
    {
        EnsureHealthy();
        var before = _entries.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.OrdinalIgnoreCase);
        try
        {
            mutation();
            Persist();
        }
        catch
        {
            _entries = before;
            throw;
        }
    }

    private void Persist()
    {
        var payload = JsonSerializer.Serialize(new BackupStateFile
        {
            SchemaVersion = CurrentSchemaVersion,
            Entries = _entries
        }, JsonOptions);
        var temp = Path.Combine(BackupDirectory, "state." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            Directory.CreateDirectory(BackupDirectory);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            {
                writer.Write(payload);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, StateFilePath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BackupStorageException($"Не удалось надёжно сохранить резервные копии в {BackupDirectory}: {ex.Message}", ex);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static void EnsureSecureDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
            return;

        var info = new DirectoryInfo(directory);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inheritance = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sidType in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
        {
            var sid = new SecurityIdentifier(sidType, null);
            security.AddAccessRule(new FileSystemAccessRule(
                sid, FileSystemRights.FullControl, inheritance, PropagationFlags.None, AccessControlType.Allow));
        }
        FileSystemAclExtensions.SetAccessControl(info, security);
    }

    private static void WriteBytesAtomically(string path, byte[] bytes)
    {
        var dir = Path.GetDirectoryName(path) ?? Path.GetPathRoot(path)!;
        var temp = Path.Combine(dir, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    internal sealed class BackupStateFile
    {
        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public Dictionary<string, BackupEntry> Entries { get; set; } = [];
    }

    internal enum EntryKind
    {
        Registry,
        Service,
        Hosts,
        PowerPlan
    }

    internal sealed class BackupEntry
    {
        public EntryKind Kind { get; set; }
        public string? RegistryPath { get; set; }
        public string? RegistryKey { get; set; }
        public string? OriginalValue { get; set; }
        public string? AppliedValue { get; set; }
        public bool? AppliedExisted { get; set; }
        public RegistryValueKind ValueKind { get; set; }
        public RegistryValueKind AppliedKind { get; set; }
        public bool Existed { get; set; }
        public string? ServiceName { get; set; }
        public string? OriginalStartupType { get; set; }
        public string? AppliedStartupType { get; set; }
        public string? FilePath { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;

        public BackupEntry Clone() => (BackupEntry)MemberwiseClone();
    }
}

public class RestoreReport
{
    public int Restored { get; set; }
    public int AlreadyOriginal { get; set; }
    public int Failed { get; set; }
    public int Conflicts { get; set; }
    public List<string> Errors { get; } = [];
    public bool FullyResolved => Failed == 0 && Conflicts == 0;
}
