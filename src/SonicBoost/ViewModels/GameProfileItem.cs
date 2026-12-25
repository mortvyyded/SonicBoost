using CommunityToolkit.Mvvm.ComponentModel;
using SonicBoost.Core.Gaming;

namespace SonicBoost.ViewModels;

public partial class GameProfileItem : ObservableObject
{
    public GameProfile Profile { get; }

    public string Id => Profile.Id;
    public string Name => Profile.Name;
    public string Description => Profile.Description;
    public string Note => Profile.Note;

    [ObservableProperty] private bool _isApplied;
    [ObservableProperty] private bool _isPartiallyApplied;
    [ObservableProperty] private string _statusText = "Не проверен";
    [ObservableProperty] private string _statusBrush = "#9EA7B8";
    [ObservableProperty] private string _statusBackground = "#149EA7B8";
    [ObservableProperty] private string _actionLabel = "Применить профиль";

    public GameProfileItem(GameProfile profile)
    {
        Profile = profile;
    }

    public void UpdateStatus(GameProfileStatus status)
    {
        IsApplied = status.IsApplied;
        IsPartiallyApplied = status.IsPartiallyApplied;
        if (status.IsApplied)
        {
            StatusText = "✓ Применён";
            StatusBrush = "#5EEAD4";
            StatusBackground = "#262DD4BF";
            ActionLabel = "Проверить снова";
        }
        else if (status.IsPartiallyApplied)
        {
            StatusText = $"Применён частично · {status.AppliedCount} из {status.TotalCount}";
            StatusBrush = "#8DCBFF";
            StatusBackground = "#241E90FF";
            ActionLabel = "Применить профиль";
        }
        else
        {
            StatusText = "Не применён";
            StatusBrush = "#9EA7B8";
            StatusBackground = "#149EA7B8";
            ActionLabel = "Применить профиль";
        }
    }
}
