using System.Windows;
using System.Windows.Controls;
using SonicBoost.ViewModels;

namespace SonicBoost.Views;

public partial class GameModePage : Page
{
    private readonly GameModeViewModel _vm;

    public GameModePage(GameModeViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    private async void Page_Loaded(object sender, RoutedEventArgs e)
    {
        await _vm.RefreshCommand.ExecuteAsync(null);
    }
}
