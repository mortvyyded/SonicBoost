using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonicBoost.Core.Logging;
using SonicBoost.Core.Privacy;
using SonicBoost.Core.Tweaks.Models;
using SonicBoost.Helpers;
using System.Collections.ObjectModel;

namespace SonicBoost.ViewModels;

public partial class PrivacyViewModel : ObservableObject
{
    private readonly PrivacyService _privacy;
    private readonly LogService _log;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _hostsStatus = "Не применено";
    [ObservableProperty] private bool _isError;

    public ObservableCollection<TweakItem> Tweaks { get; } = [];

    public PrivacyViewModel(PrivacyService privacy, LogService log)
    {
        _privacy = privacy;
        _log = log;
    }

    [RelayCommand]
    private async Task LoadTweaksAsync()
    {
        IsLoading = true;
        IsError = false;
        HostsStatus = "Сканирование настроек...";
        Tweaks.Clear();

        await Task.Run(() =>
        {
            var tweaks = _privacy.GetPrivacyTweaks();
            foreach (var t in tweaks) t.IsEnabled = _privacy.IsTweakApplied(t);
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                foreach (var t in tweaks) Tweaks.Add(t);
            });
        });

        var applied = Tweaks.Count(t => t.IsEnabled);
        var hostsBlocked = SafeAreHostsBlocked();
        HostsStatus = $"Твиков конфиденциальности: {Tweaks.Count}, применено: {applied}. " +
                      $"Блок в hosts: {(hostsBlocked ? "установлен" : "отсутствует")}";
        _log.Info(HostsStatus);
        IsLoading = false;
    }

    /// <summary>
    /// IsEnabled на входе — запрос пользователя (ToggleButton пишет его до
    /// выполнения команды). Итоговое состояние перечитывается из реестра.
    /// </summary>
    [RelayCommand]
    private async Task ToggleTweakAsync(TweakItem tweak)
    {
        var requested = tweak.IsEnabled;

        tweak.IsApplying = true;
        IsError = false;

        try
        {
            await Task.Run(() =>
            {
                if (requested)
                    _privacy.ApplyTweak(tweak);
                else
                    _privacy.RevertTweak(tweak);
            });

            var verified = _privacy.IsTweakApplied(tweak);
            tweak.IsEnabled = verified;

            if (verified == requested)
            {
                HostsStatus = requested
                    ? $"✓ Применено и проверено: {tweak.Name}"
                    : $"✓ Отменено: {tweak.Name}";
                _log.Info(HostsStatus);
            }
            else
            {
                IsError = true;
                HostsStatus = $"⚠ {tweak.Name} — значение в реестре не изменилось";
                _log.Warn($"{tweak.Name} — значение не изменилось. Путь: {tweak.RegistryPath}\\{tweak.RegistryKey}");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            IsError = true;
            HostsStatus = $"⛔ Нет прав: {tweak.Name} — запустите от имени администратора";
            _log.Error($"Нет прав: {tweak.Name}", ex);
            tweak.IsEnabled = _privacy.IsTweakApplied(tweak);
        }
        catch (Exception ex)
        {
            IsError = true;
            HostsStatus = $"❌ Ошибка: {tweak.Name} — {ex.Message}";
            _log.Error($"Ошибка: {tweak.Name}", ex);
            tweak.IsEnabled = _privacy.IsTweakApplied(tweak);
        }
        finally
        {
            tweak.IsApplying = false;
        }
    }

    [RelayCommand]
    private async Task BlockTelemetryHostsAsync()
    {
        IsError = false;
        try
        {
            await Task.Run(() => _privacy.BlockTelemetryHosts());
            HostsStatus = "✓ Хосты телеметрии заблокированы";
            _log.Info("Хосты телеметрии заблокированы");
        }
        catch (Exception ex)
        {
            IsError = true;
            HostsStatus = $"❌ Ошибка: {ex.Message}";
            _log.Error("Ошибка блокировки хостов", ex);
        }
    }

    /// <summary>Чтение hosts может упасть на правах — это не повод ломать загрузку страницы.</summary>
    private bool SafeAreHostsBlocked()
    {
        try { return _privacy.AreTelemetryHostsBlocked(); }
        catch (Exception ex)
        {
            _log.Warn($"Не удалось прочитать hosts: {ex.Message}");
            return false;
        }
    }

    /// <summary>Снимает блок SonicBoost из hosts — раньше обратной операции не было вообще.</summary>
    [RelayCommand]
    private async Task UnblockTelemetryHostsAsync()
    {
        IsError = false;
        try
        {
            var removed = await Task.Run(() => _privacy.UnblockTelemetryHosts());
            HostsStatus = removed
                ? "✓ Блок SonicBoost удалён из hosts"
                : "В hosts нет блока SonicBoost — нечего снимать";
            _log.Info(HostsStatus);
        }
        catch (Exception ex)
        {
            IsError = true;
            HostsStatus = $"❌ Ошибка: {ex.Message}";
            _log.Error("Ошибка снятия блокировки хостов", ex);
        }
    }

    /// <summary>
    /// Применяет только твики реестра. Раньше эта кнопка вдобавок молча
    /// правила файл hosts — для этого есть отдельная кнопка, и неявное
    /// изменение системного файла оттуда убрано.
    /// </summary>
    [RelayCommand]
    private async Task ApplyAllAsync()
    {
        var toApply = Tweaks.Where(t => !t.IsEnabled).ToList();

        if (toApply.Count == 0)
        {
            HostsStatus = "Все настройки уже применены";
            return;
        }

        if (!UserPrompt.Confirm(
                "Применить все настройки конфиденциальности?",
                $"Будет изменено параметров реестра: {toApply.Count}.\n\n" +
                "Файл hosts эта кнопка не трогает — для него есть отдельная «Заблокировать хосты».\n" +
                "Исходные значения сохраняются, откатить всё можно в разделе «Откат».\n\n" +
                "Продолжить?"))
        {
            HostsStatus = "Отменено пользователем";
            return;
        }

        IsLoading = true;
        IsError = false;
        int applied = 0;
        int failed = 0;

        await Task.Run(() =>
        {
            foreach (var t in toApply)
            {
                try
                {
                    _privacy.ApplyTweak(t);
                    t.IsEnabled = _privacy.IsTweakApplied(t);
                    if (t.IsEnabled) applied++;
                    else failed++;
                }
                catch (Exception ex)
                {
                    failed++;
                    _log.Error($"ApplyAll — {t.Name}", ex);
                }
            }
        });

        if (failed > 0)
        {
            IsError = true;
            HostsStatus = $"Применено: {applied}, ошибок: {failed}";
        }
        else
        {
            HostsStatus = $"✓ Применено настроек: {applied}";
        }
        _log.Info(HostsStatus);
        IsLoading = false;
    }
}
