using SonicBoost.ViewModels;
using System.Windows;
using System.Windows.Controls;

namespace SonicBoost.Views;

public partial class BackupPage : Page
{
    private readonly BackupViewModel _vm;

    public BackupPage(BackupViewModel vm)
    {
        _vm = vm;
        DataContext = vm;
        InitializeComponent();
    }

    private void Page_Loaded(object sender, RoutedEventArgs e)
    {
        _vm.RefreshCommand.Execute(null);
    }
}
