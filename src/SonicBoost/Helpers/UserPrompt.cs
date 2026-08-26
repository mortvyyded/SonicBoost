using System.Windows;

namespace SonicBoost.Helpers;

/// <summary>
/// Подтверждения для массовых операций. Кнопки «Применить все» меняли систему
/// пачкой без единого вопроса — при этом до появления отката вернуть всё было
/// нечем. Теперь пользователь видит, сколько и чего именно сейчас изменится.
/// </summary>
public static class UserPrompt
{
    public static bool Confirm(string title, string message)
    {
        return Application.Current.Dispatcher.Invoke(() =>
            MessageBox.Show(
                message,
                title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes);
    }

    public static void Info(string title, string message)
    {
        Application.Current.Dispatcher.Invoke(() =>
            MessageBox.Show(message, title, MessageBoxButton.OK, MessageBoxImage.Information));
    }
}
