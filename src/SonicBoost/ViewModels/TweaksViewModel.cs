using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonicBoost.Core.Logging;
using SonicBoost.Core.Tweaks;
using SonicBoost.Core.Tweaks.Models;
using SonicBoost.Helpers;
using System.Collections.ObjectModel;

namespace SonicBoost.ViewModels;

public partial class TweaksViewModel : ObservableObject
{
    private readonly TweakEngine _engine;
    private readonly LogService _log;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isError;

    public ObservableCollection<TweakItem> Tweaks { get; } = [];

    public TweaksViewModel(TweakEngine engine, LogService log)
    {
        _engine = engine;
        _log = log;
    }

    [RelayCommand]
    private async Task LoadTweaksAsync()
    {
        IsLoading = true;
        IsError = false;
        StatusMessage = "Сканирование текущих настроек...";
        Tweaks.Clear();

        await Task.Run(() =>
        {
            var tweaks = _engine.GetAllTweaks();
            foreach (var tweak in tweaks)
            {
                tweak.IsEnabled = _engine.IsTweakApplied(tweak);
            }

            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                foreach (var t in tweaks) Tweaks.Add(t);
            });
        });

        var applied = Tweaks.Count(t => t.IsEnabled);
        StatusMessage = $"Загружено {Tweaks.Count} твиков, из них применено: {applied}";
        _log.Info(StatusMessage);
        IsLoading = false;
    }

    /// <summary>
    /// Привязана к переключателю карточки. ToggleButton успевает записать в
    /// IsEnabled новое значение до выполнения команды (OnToggle идёт раньше
    /// OnClick), поэтому здесь IsEnabled — это ЗАПРОС пользователя, а не
    /// текущее состояние реестра. По итогам записи значение перечитывается
    /// из реестра, и переключатель отражает факт, а не желание.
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
                    _engine.ApplyTweak(tweak);
                else
                    _engine.RevertTweak(tweak);
            });

            var verified = _engine.IsTweakApplied(tweak);
            tweak.IsEnabled = verified;

            if (verified == requested)
            {
                StatusMessage = requested
                    ? $"✓ Применено и проверено: {tweak.Name}"
                    : $"✓ Отменено: {tweak.Name}";
                _log.Info(StatusMessage);
            }
            else
            {
                IsError = true;
                StatusMessage = $"⚠ {tweak.Name} — значение в реестре не изменилось";
                _log.Warn($"{tweak.Name} — значение не изменилось. Путь: {tweak.RegistryPath}\\{tweak.RegistryKey}");
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            IsError = true;
            StatusMessage = $"⛔ Нет прав: {tweak.Name} — запустите от имени администратора";
            _log.Error($"Нет прав: {tweak.Name}", ex);
            tweak.IsEnabled = _engine.IsTweakApplied(tweak);
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Ошибка: {tweak.Name} — {ex.Message}";
            _log.Error($"Ошибка при изменении: {tweak.Name}", ex);
            tweak.IsEnabled = _engine.IsTweakApplied(tweak);
        }
        finally
        {
            tweak.IsApplying = false;
        }
    }

    [RelayCommand]
    private async Task ApplyAllAsync()
    {
        var toApply = Tweaks.Where(t => !t.IsEnabled && t.Risk != TweakRisk.Advanced).ToList();
        var skippedAdvanced = Tweaks.Count(t => !t.IsEnabled && t.Risk == TweakRisk.Advanced);

        if (toApply.Count == 0)
        {
            StatusMessage = "Все твики уже применены";
            return;
        }

        var moderate = toApply.Count(t => t.Risk == TweakRisk.Moderate);
        var advanced = toApply.Count(t => t.Risk == TweakRisk.Advanced);

        if (!UserPrompt.Confirm(
                "Применить рекомендуемые твики?",
                $"Будет изменено параметров реестра: {toApply.Count}.\n" +
                $"Из них с пометкой «Умеренно»: {moderate}. Твики «Продвинуто» автоматически не включаются (пропущено: {skippedAdvanced}) — включайте их вручную после сравнения эффекта.\n\n" +
                "Исходные значения сохраняются, откатить применённое можно в разделе «Откат». Некоторые параметры вступают в силу после перезапуска." +
                "\n\nПродолжить?"))
        {
            StatusMessage = "Отменено пользователем";
            return;
        }

        IsLoading = true;
        IsError = false;
        int applied = 0;
        int failed = 0;
        var errors = new List<string>();

        await Task.Run(() =>
        {
            foreach (var tweak in toApply)
            {
                try
                {
                    _engine.ApplyTweak(tweak);
                    tweak.IsEnabled = _engine.IsTweakApplied(tweak);
                    if (tweak.IsEnabled) applied++;
                    else { failed++; errors.Add(tweak.Name); }
                }
                catch (Exception ex)
                {
                    failed++;
                    errors.Add($"{tweak.Name}: {ex.Message}");
                    _log.Error($"ApplyAll — {tweak.Name}", ex);
                }
            }
        });

        if (failed > 0)
        {
            IsError = true;
            StatusMessage = $"Применено: {applied}, ошибок: {failed}. {string.Join("; ", errors.Take(3))}";
        }
        else
        {
            StatusMessage = applied > 0
                ? $"✓ Применено твиков: {applied}. Готово!"
                : "Все твики уже применены";
        }
        _log.Info(StatusMessage);
        IsLoading = false;
    }
}
