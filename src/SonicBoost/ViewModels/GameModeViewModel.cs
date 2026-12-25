using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonicBoost.Core.Gaming;
using SonicBoost.Core.Logging;
using SonicBoost.Core.Tweaks;
using SonicBoost.Helpers;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SonicBoost.ViewModels;

public partial class SelectableProcess : ObservableObject
{
    public int Pid { get; init; }
    public string Name { get; init; } = "";
    public string WindowTitle { get; init; } = "";
    public string DisplayName => $"{Name} · PID {Pid}";

    [ObservableProperty] private bool _isSelected;
}

public partial class GameModeViewModel : ObservableObject
{
    private readonly TweakEngine _engine;
    private readonly SystemMetricsService _metrics;
    private readonly GameSessionService _session;
    private readonly StartupNoiseService _startup;
    private readonly GameProfileStore _profileStore;
    private readonly LogService _log;
    private List<GameProfile> _importedProfiles = [];

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private string _cpuUsage = "—";
    [ObservableProperty] private string _memoryUsage = "—";
    [ObservableProperty] private string _processCount = "—";
    [ObservableProperty] private string _powerPlanName = "—";
    [ObservableProperty] private string _lastMeasured = "Ещё не измерялось";
    [ObservableProperty] private bool _isSessionActive;
    [ObservableProperty] private string _sessionSummary = "Игровая сессия не запущена.";
    [ObservableProperty] private bool _switchPowerPlan = true;

    public ObservableCollection<GameProfileItem> Profiles { get; } = [];
    public ObservableCollection<SelectableProcess> Processes { get; } = [];
    public ObservableCollection<StartupEntry> StartupEntries { get; } = [];

    public GameModeViewModel(TweakEngine engine, SystemMetricsService metrics, GameSessionService session,
        StartupNoiseService startup, GameProfileStore profileStore, LogService log)
    {
        _engine = engine;
        _metrics = metrics;
        _session = session;
        _startup = startup;
        _profileStore = profileStore;
        _log = log;
        try
        {
            _importedProfiles = _profileStore.Load(_engine.GetAllTweaks()).ToList();
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"⚠ Сохранённые профили не загружены: {ex.Message}";
            _log.Error("GameMode profile store load", ex);
        }
        RebuildProfiles();
        IsSessionActive = _session.HasJournal;
    }

    private void RebuildProfiles()
    {
        Profiles.Clear();
        var imported = _importedProfiles.ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var builtIn in GameProfileCatalog.All())
        {
            Profiles.Add(new GameProfileItem(imported.TryGetValue(builtIn.Id, out var overridden) ? overridden : builtIn));
            emitted.Add(builtIn.Id);
        }
        foreach (var profile in _importedProfiles)
        {
            if (emitted.Add(profile.Id))
                Profiles.Add(new GameProfileItem(profile));
        }
        RefreshProfileStates();
    }

    private GameProfileStatus EvaluateProfile(GameProfile profile)
        => GameProfileCatalog.Evaluate(profile, _engine.GetAllTweaks(), _engine.IsTweakApplied);

    private void RefreshProfileStates()
    {
        foreach (var item in Profiles)
            item.UpdateStatus(EvaluateProfile(item.Profile));
    }

    private static bool SameProfile(GameProfile left, GameProfile right)
        => left.Id == right.Id && left.Name == right.Name && left.Description == right.Description &&
           left.Note == right.Note && left.TweakIds.SequenceEqual(right.TweakIds, StringComparer.Ordinal);

    [RelayCommand]
    private void ExportProfiles()
    {
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Экспорт профилей SonicBoost",
            FileName = "sonicboost-profiles.json",
            Filter = "JSON профилей SonicBoost (*.json)|*.json|Все файлы (*.*)|*.*",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            var json = GameProfileTransfer.Export(Profiles.Select(item => item.Profile));
            File.WriteAllText(dialog.FileName, json, new UTF8Encoding(false));
            IsError = false;
            StatusMessage = $"✓ Профили экспортированы: {Profiles.Count} шт. Файл не содержит резервных копий реестра или данных Windows.";
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Не удалось экспортировать профили: {ex.Message}";
            _log.Error("GameMode profile export", ex);
        }
    }

    [RelayCommand]
    private void ImportProfiles()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Импорт профилей SonicBoost",
            Filter = "JSON профилей SonicBoost (*.json)|*.json|Все файлы (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            var info = new FileInfo(dialog.FileName);
            if (info.Length > GameProfileTransfer.MaxFileBytes)
                throw new InvalidDataException($"Файл больше допустимых {GameProfileTransfer.MaxFileBytes / 1024} КБ.");
            var imported = GameProfileTransfer.ParseImport(File.ReadAllText(dialog.FileName, Encoding.UTF8), _engine.GetAllTweaks());
            var existing = Profiles.ToDictionary(p => p.Id, p => p.Profile, StringComparer.OrdinalIgnoreCase);
            var target = _importedProfiles.ToList();
            var changed = imported.Count(p => !existing.TryGetValue(p.Id, out var current) || !SameProfile(current, p));
            if (changed == 0)
            {
                IsError = false;
                StatusMessage = $"✓ Проверка пройдена: все {imported.Count} профилей уже есть без изменений. Импортировать нечего.";
                return;
            }

            var preview = string.Join("\n", imported.Take(10).Select(p => $"• {p.Name} — настроек: {p.TweakIds.Count}"));
            if (imported.Count > 10)
                preview += $"\n… и ещё {imported.Count - 10}.";
            if (!UserPrompt.Confirm(
                    "Импортировать профили SonicBoost?",
                    $"Проверка пройдена. Профилей в файле: {imported.Count}, новых или изменённых: {changed}.\n\n{preview}\n\n" +
                    "Определения профилей будут сохранены. Настройки Windows не изменятся до нажатия «Применить профиль»."))
                return;

            foreach (var profile in imported)
            {
                if (existing.TryGetValue(profile.Id, out var current) && SameProfile(current, profile))
                    continue;
                target.RemoveAll(p => string.Equals(p.Id, profile.Id, StringComparison.OrdinalIgnoreCase));
                target.Add(profile);
            }
            _profileStore.Save(target, _engine.GetAllTweaks());
            _importedProfiles = target;
            RebuildProfiles();
            IsError = false;
            StatusMessage = $"✓ Импортировано профилей: {imported.Count} (новых или изменённых: {changed}). Системные настройки не менялись.";
            _log.Info("GameMode profile import: " + StatusMessage);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Импорт не выполнен: {ex.Message}";
            _log.Error("GameMode profile import", ex);
        }
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        IsError = false;
        try
        {
            var snapshot = await Task.Run(() => _metrics.Capture(TimeSpan.FromMilliseconds(300)));
            CpuUsage = $"{snapshot.CpuLoadPercent:F1}%";
            MemoryUsage = $"{snapshot.UsedMemoryGigabytes:F1} / {snapshot.TotalMemoryGigabytes:F1} ГБ ({snapshot.MemoryUsedPercent:F0}%)";
            ProcessCount = snapshot.ProcessCount.ToString();
            PowerPlanName = snapshot.PowerPlanName;
            LastMeasured = snapshot.TimestampLocal.ToString("HH:mm:ss");

            var selectedPids = Processes.Where(p => p.IsSelected).Select(p => p.Pid).ToHashSet();
            var candidates = await Task.Run(DiscoverWindowedProcesses);
            Processes.Clear();
            foreach (var candidate in candidates)
            {
                candidate.IsSelected = selectedPids.Contains(candidate.Pid);
                Processes.Add(candidate);
            }

            var entries = await Task.Run(() => _startup.GetEntries());
            StartupEntries.Clear();
            foreach (var entry in entries)
                StartupEntries.Add(entry);

            IsSessionActive = _session.HasJournal;
            SessionSummary = IsSessionActive
                ? "Есть активный или незавершённый журнал сессии. Нажмите «Завершить сессию», чтобы вернуть приоритеты и план питания."
                : "Игровая сессия не запущена.";
            RefreshProfileStates();
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Не удалось обновить данные: {ex.Message}";
            _log.Error("GameMode — обновление", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static List<SelectableProcess> DiscoverWindowedProcesses()
    {
        var result = new List<SelectableProcess>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                if (process.Id == Environment.ProcessId || process.MainWindowHandle == IntPtr.Zero ||
                    string.IsNullOrWhiteSpace(process.MainWindowTitle))
                    continue;
                result.Add(new SelectableProcess
                {
                    Pid = process.Id,
                    Name = process.ProcessName,
                    WindowTitle = process.MainWindowTitle
                });
            }
            catch
            {
                // Процесс мог завершиться между перечислением и чтением заголовка.
            }
            finally
            {
                process.Dispose();
            }
        }
        return result.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(p => p.Pid).ToList();
    }

    [RelayCommand]
    private async Task ApplyProfileAsync(GameProfileItem? item)
    {
        if (item is null || IsBusy)
            return;
        if (item.IsApplied)
        {
            await CheckProfileAsync(item);
            return;
        }
        var profile = item.Profile;
        if (!UserPrompt.Confirm(
                $"Применить профиль «{profile.Name}»?",
                profile.Description + "\n\n" + profile.Note +
                "\n\nБудут изменены только ещё не применённые параметры. Исходные значения сохраняются в «Откате»."))
            return;

        IsBusy = true;
        IsError = false;
        StatusMessage = $"Применение профиля «{profile.Name}»...";
        try
        {
            var result = await Task.Run(() =>
            {
                var resolved = GameProfileCatalog.Resolve(profile, _engine.GetAllTweaks());
                var applied = 0;
                var already = 0;
                var errors = new List<string>();
                foreach (var tweak in resolved)
                {
                    try
                    {
                        if (_engine.IsTweakApplied(tweak))
                        {
                            already++;
                            continue;
                        }
                        _engine.ApplyTweak(tweak);
                        if (_engine.IsTweakApplied(tweak)) applied++;
                        else errors.Add($"{tweak.Name}: не подтверждено");
                    }
                    catch (Exception ex)
                    {
                        errors.Add($"{tweak.Name}: {ex.Message}");
                    }
                }
                return (Applied: applied, Already: already, Errors: errors, Total: resolved.Count);
            });

            IsError = result.Errors.Count > 0;
            StatusMessage = (IsError ? "⚠ " : "✓ ") +
                $"Профиль «{profile.Name}»: применено {result.Applied}, уже было {result.Already}, ошибок {result.Errors.Count}. {profile.Note}" +
                (result.Errors.Count == 0 ? "" : " " + string.Join("; ", result.Errors.Take(3)));
            if (IsError) _log.Warn("GameMode profile: " + StatusMessage);
            else _log.Info("GameMode profile: " + StatusMessage);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Не удалось применить профиль: {ex.Message}";
            _log.Error("GameMode profile", ex);
        }
        finally
        {
            IsBusy = false;
            item.UpdateStatus(EvaluateProfile(profile));
        }
    }

    private async Task CheckProfileAsync(GameProfileItem item)
    {
        IsBusy = true;
        IsError = false;
        StatusMessage = $"Проверка профиля «{item.Name}»...";
        try
        {
            var status = await Task.Run(() => EvaluateProfile(item.Profile));
            item.UpdateStatus(status);
            IsError = !status.IsApplied;
            StatusMessage = status.IsApplied
                ? $"✓ Профиль «{item.Name}»: применены все настройки ({status.TotalCount} из {status.TotalCount})."
                : $"⚠ Профиль «{item.Name}»: применено {status.AppliedCount} из {status.TotalCount}. Нажмите «Применить профиль», чтобы дополнить.";
            if (IsError) _log.Warn("GameMode profile check: " + StatusMessage);
            else _log.Info("GameMode profile check: " + StatusMessage);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Не удалось проверить профиль: {ex.Message}";
            _log.Error("GameMode profile check", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task StartSessionAsync()
    {
        if (IsBusy)
            return;
        var selected = Processes.Where(p => p.IsSelected).ToList();
        if (selected.Count == 0 && !SwitchPowerPlan)
        {
            StatusMessage = "Выберите хотя бы один процесс или включите переключение плана питания.";
            IsError = true;
            return;
        }

        var names = selected.Count == 0
            ? "процессы не выбраны"
            : string.Join(", ", selected.Take(8).Select(p => p.Name)) + (selected.Count > 8 ? $" и ещё {selected.Count - 8}" : "");
        if (!UserPrompt.Confirm(
                "Запустить игровую сессию?",
                $"Выбранные процессы: {names}.\n" +
                (SwitchPowerPlan ? "Активный план питания будет временно переключён на «Высокая производительность» (если он доступен).\n" : "План питания меняться не будет.\n") +
                "Приоритет выбранных процессов станет Idle — не выбирайте игру или критичные для отклика приложения, если не хотите снижать их приоритет.\n\n" +
                "После «Завершить сессию» (или при следующем запуске после сбоя) SonicBoost вернёт сохранённые значения, не перетирая внешние изменения."))
            return;

        IsBusy = true;
        IsError = false;
        try
        {
            var outcome = await Task.Run(() => _session.Start(selected.Select(p => p.Pid), SwitchPowerPlan));
            IsSessionActive = _session.HasJournal;
            IsError = !outcome.Success;
            SessionSummary = outcome.Message;
            StatusMessage = outcome.Message;
            if (outcome.Success) _log.Info("GameSession: " + outcome.Message);
            else _log.Warn("GameSession: " + outcome.Message);
        }
        catch (Exception ex)
        {
            IsError = true;
            SessionSummary = $"Ошибка запуска сессии: {ex.Message}";
            StatusMessage = SessionSummary;
            _log.Error("GameSession start", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task StopSessionAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        IsError = false;
        try
        {
            var outcome = await Task.Run(() => _session.Stop());
            IsSessionActive = _session.HasJournal;
            IsError = !outcome.Success;
            SessionSummary = outcome.Message;
            StatusMessage = outcome.Message;
            if (outcome.Success) _log.Info("GameSession: " + outcome.Message);
            else _log.Warn("GameSession: " + outcome.Message);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Не удалось завершить сессию: {ex.Message}";
            _log.Error("GameSession stop", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DisableStartupAsync(StartupEntry? entry)
    {
        if (entry is null || IsBusy)
            return;
        if (!UserPrompt.Confirm(
                "Отключить автозапуск?",
                $"«{entry.Name}»\n{entry.Command}\n\n" +
                "Запись будет удалена из автозагрузки Windows, но её исходное значение сохранится в резервной копии SonicBoost. " +
                "Вернуть автозапуск можно в разделе «Откат». Это не удаляет саму программу."))
            return;

        IsBusy = true;
        IsError = false;
        try
        {
            var disabled = await Task.Run(() => _startup.Disable(entry));
            if (disabled)
            {
                StartupEntries.Remove(entry);
                StatusMessage = $"✓ Автозапуск «{entry.Name}» отключён и сохранён в «Откат».";
                _log.Info("StartupNoise: " + StatusMessage);
            }
            else
            {
                IsError = true;
                StatusMessage = $"⚠ Запись автозапуска «{entry.Name}» не найдена или не удалилась.";
                _log.Warn("StartupNoise: " + StatusMessage);
            }
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Не удалось отключить автозапуск «{entry.Name}»: {ex.Message}";
            _log.Error("StartupNoise disable", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }
}
