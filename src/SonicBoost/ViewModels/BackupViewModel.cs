using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SonicBoost.Core.Backup;
using SonicBoost.Core.Logging;
using SonicBoost.Helpers;
using System.Diagnostics;
using System.IO;

namespace SonicBoost.ViewModels;

/// <summary>
/// Раздел «Откат». До этого приложение вообще не имело пути назад: бэкап жил
/// только в памяти процесса и никуда не сохранялся, а RestoreAll не вызывался
/// ни из одного места UI.
/// </summary>
public partial class BackupViewModel : ObservableObject
{
    private readonly BackupService _backup;
    private readonly LogService _log;

    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isError;
    [ObservableProperty] private int _changeCount;
    [ObservableProperty] private string _oldestChange = "—";

    public string BackupDirectory => _backup.BackupDirectory;

    public BackupViewModel(BackupService backup, LogService log)
    {
        _backup = backup;
        _log = log;
    }

    [RelayCommand]
    private void Refresh()
    {
        ChangeCount = _backup.BackupCount;

        var oldest = _backup.OldestChangeUtc;
        OldestChange = oldest.HasValue
            ? oldest.Value.ToLocalTime().ToString("dd.MM.yyyy HH:mm")
            : "—";

        StatusMessage = ChangeCount == 0
            ? "Изменений, сделанных SonicBoost, не зарегистрировано"
            : $"Записано изменений для отката: {ChangeCount}";
    }

    [RelayCommand]
    private async Task RestoreAllAsync()
    {
        if (_backup.BackupCount == 0)
        {
            StatusMessage = "Откатывать нечего";
            return;
        }

        if (!UserPrompt.Confirm(
                "Откатить все изменения?",
                $"Будет возвращено к исходному состоянию записей: {_backup.BackupCount}.\n\n" +
                "Параметры реестра вернутся к значениям, которые были до SonicBoost " +
                "(созданные нами параметры будут удалены), службам вернётся исходный тип запуска.\n\n" +
                "Часть изменений применяется только после перезагрузки.\n\n" +
                "Продолжить?"))
        {
            StatusMessage = "Отменено пользователем";
            return;
        }

        IsBusy = true;
        IsError = false;

        try
        {
            var report = await Task.Run(() => _backup.RestoreAll());

            if (report.Failed > 0)
            {
                IsError = true;
                StatusMessage = $"Откачено: {report.Restored}, не удалось: {report.Failed}. " +
                                string.Join("; ", report.Errors.Take(3));
                _log.Warn(StatusMessage);
            }
            else
            {
                StatusMessage = $"✓ Откачено записей: {report.Restored}. Рекомендуется перезагрузка.";
                _log.Info(StatusMessage);
            }
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Ошибка отката: {ex.Message}";
            _log.Error("Ошибка отката", ex);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    /// <summary>
    /// Отдаёт .reg (и .bat для служб) — путь отката, не зависящий от самого
    /// приложения. Именно этих файлов не хватало пользователям в issue #3.
    /// </summary>
    [RelayCommand]
    private async Task ExportRestoreFilesAsync()
    {
        if (_backup.BackupCount == 0)
        {
            StatusMessage = "Нечего экспортировать";
            return;
        }

        IsBusy = true;
        IsError = false;

        try
        {
            var (reg, bat) = await Task.Run(() =>
                (_backup.ExportRestoreReg(), _backup.ExportRestoreServicesScript()));

            StatusMessage = bat == null
                ? $"✓ Сохранено: {Path.GetFileName(reg)}"
                : $"✓ Сохранено: {Path.GetFileName(reg)} и {Path.GetFileName(bat)}";
            _log.Info($"Экспорт отката: {reg}{(bat == null ? "" : " + " + bat)}");

            OpenBackupFolder();
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Ошибка экспорта: {ex.Message}";
            _log.Error("Ошибка экспорта отката", ex);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenBackupFolder()
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", _backup.BackupDirectory)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            IsError = true;
            StatusMessage = $"❌ Не удалось открыть папку: {ex.Message}";
            _log.Error("Не удалось открыть папку бэкапов", ex);
        }
    }
}
