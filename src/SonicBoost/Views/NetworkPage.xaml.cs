using SonicBoost.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace SonicBoost.Views;

public partial class NetworkPage : Page
{
    private readonly NetworkViewModel _vm;

    public NetworkPage(NetworkViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        // Перечитываем состояние при каждом заходе на страницу: иначе после
        // отката или изменений извне бейджи показывали бы устаревшую картину.
        await _vm.LoadTweaksCommand.ExecuteAsync(null);
    }
}
