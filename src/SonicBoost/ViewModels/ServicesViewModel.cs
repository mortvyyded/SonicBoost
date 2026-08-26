using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonicBoost.Core.Logging;
using SonicBoost.Core.Services;
using SonicBoost.Core.Tweaks.Models;
using SonicBoost.Helpers;
using System.Collections.ObjectModel;
using System.ServiceProcess;

namespace SonicBoost.ViewModels;

public partial class ServicesViewModel : ObservableObject
{
    private readonly ServiceManager _manager;
    private readonly LogService _log;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isError;

    public ObservableCollection<ServiceItem> Services { get; } = [];

    public ServicesViewModel(ServiceManager manager, LogService log)
    {
        _manager = manager;
        _log = log;
    }

    [RelayCommand]
    private async Task LoadServicesAsync()
    {
        IsLoading = true;
        IsError = false;
        StatusMessage = "Сканирование служб...";
        Services.Clear();

        var items = await Task.Run(() => _manager.GetOptimizableServices());
        foreach (var item in items) Services.Add(item);

        var disabled = items.Count(s => s.IsDisabledByUser);
        StatusMessage = $"Найдено служб: {items.Count}, отключено: {disabled}";
        _log.Info(StatusMessage);
        IsLoading = false;
    }

    /// <summary>
    /// IsDisabledByUser на входе — запрос пользователя (ToggleButton пишет его
    /// до выполнения команды): true — отключить службу, false — вернуть.
    /// Фактическое состояние затем перечитывается через ServiceController.
    /// </summary>
    [RelayCommand]
    private async Task ToggleServiceAsync(ServiceItem item)
    {
        var shouldDisable = item.IsDisabledByUser;
        var originalKnown = _manager.KnowsOriginalStartupType(item.ServiceName);

        item.IsApplying = true;
        IsError = false;

        try
        {
            await Task.Run(() =>
            {
                if (shouldDisable)
                    _manager.DisableService(item);
                else
                    _manager.EnableService(item);
            });

            await Task.Run(() => RefreshFromSystem(item));

            if (item.IsDisabledByUser == shouldDisable)
            {
                if (shouldDisable)
                    StatusMessage = $"✓ Отключена и проверена: {item.DisplayName}";
                else
                    StatusMessage = originalKnown
                        ? $"✓ Включена ({ToRussian(item.StartupType)}): {item.DisplayName}"
                        : $"✓ Включена: {item.DisplayName} — исходный тип запуска неизвестен, выставлен «Вручную»";
                _log.Info(StatusMessage);
            }
            else
            {
                IsError = true;
                StatusMessage = $"⚠ {item.DisplayName} — тип запуска не изменился (политика безопасности?)";
                _log.Warn($"{item.ServiceName} — тип запуска остался {item.StartupType}");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            IsError = true;
            StatusMessage = $"⛔ Нет прав: {item.DisplayName} — запустите от имени администратора";
            _log.Error($"Нет прав: {item.DisplayName}", ex);
            TryRefresh(item);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Ошибка: {item.DisplayName} — {ex.Message}";
            _log.Error($"Ошибка службы: {item.DisplayName}", ex);
            TryRefresh(item);
        }
        finally
        {
            item.IsApplying = false;
        }
    }

    private static void RefreshFromSystem(ServiceItem item)
    {
        using var svc = new ServiceController(item.ServiceName);
        svc.Refresh();
        item.StartupType = svc.StartType.ToString();
        item.IsDisabledByUser = svc.StartType == ServiceStartMode.Disabled;
        item.Status = svc.Status.ToString();
        item.IsRunning = svc.Status == ServiceControllerStatus.Running;
    }

    /// <summary>Возвращает переключатель к реальному состоянию, чтобы он не врал после ошибки.</summary>
    private static void TryRefresh(ServiceItem item)
    {
        try { RefreshFromSystem(item); } catch { }
    }

    private static string ToRussian(string startupType) => startupType switch
    {
        "Automatic" => "Автоматически",
        "Manual" => "Вручную",
        "Disabled" => "Отключено",
        "Boot" => "Загрузка",
        "System" => "Система",
        _ => startupType
    };

    [RelayCommand]
    private async Task DisableAllSafeAsync()
    {
        var toDisable = Services.Where(s => s.Risk == ServiceRisk.Safe && !s.IsDisabledByUser).ToList();

        if (toDisable.Count == 0)
        {
            StatusMessage = "Все безопасные службы уже отключены";
            return;
        }

        if (!UserPrompt.Confirm(
                "Отключить безопасные службы?",
                $"Будет отключено служб: {toDisable.Count}.\n\n" +
                "Исходный тип запуска каждой службы сохраняется, вернуть всё можно в разделе «Откат».\n\n" +
                "Продолжить?"))
        {
            StatusMessage = "Отменено пользователем";
            return;
        }

        IsLoading = true;
        IsError = false;
        int count = 0;
        int failed = 0;

        await Task.Run(() =>
        {
            foreach (var svc in toDisable)
            {
                try
                {
                    _manager.DisableService(svc);
                    svc.IsDisabledByUser = true;
                    count++;
                    _log.Info($"Отключена: {svc.DisplayName}");
                }
                catch (Exception ex)
                {
                    failed++;
                    _log.Error($"DisableAllSafe — {svc.DisplayName}", ex);
                }
            }
        });

        if (failed > 0)
        {
            IsError = true;
            StatusMessage = $"Отключено: {count}, ошибок: {failed}";
        }
        else
        {
            StatusMessage = count > 0
                ? $"✓ Отключено безопасных служб: {count}. Готово!"
                : "Все безопасные службы уже отключены";
        }
        _log.Info(StatusMessage);
        IsLoading = false;
    }
}
