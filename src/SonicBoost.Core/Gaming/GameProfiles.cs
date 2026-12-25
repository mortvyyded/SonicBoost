using SonicBoost.Core.Tweaks.Models;

namespace SonicBoost.Core.Gaming;

public sealed record GameProfile(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> TweakIds,
    string Note);

public readonly record struct GameProfileStatus(int AppliedCount, int TotalCount)
{
    public bool IsApplied => TotalCount > 0 && AppliedCount == TotalCount;
    public bool IsPartiallyApplied => AppliedCount > 0 && AppliedCount < TotalCount;
}

public static class GameProfileCatalog
{
    public static IReadOnlyList<GameProfile> All() =>
    [
        new(
            "game-response",
            "Игровой отклик",
            "Отключает захват Xbox Game Bar и Game DVR, включает игровой режим Windows и снимает сетевое ограничение MMCSS.",
            ["disable_game_bar", "disable_game_dvr", "game_mode", "network_throttling"],
            "Не обещает прирост FPS: эффект зависит от системы и игры. Перезапустите игру после применения."),
        new(
            "quiet-windows",
            "Меньше фонового шума",
            "Отключает фоновые UWP-приложения, веб-поиск и виджеты, а также прозрачность и анимации окон.",
            ["disable_background_apps", "disable_web_search", "disable_widgets", "disable_transparency", "disable_animations"],
            "Меняет внешний вид и поведение фоновых приложений. Все изменения обратимы в разделе «Откат»."),
        new(
            "max-performance",
            "Максимальная производительность",
            "Включает аппаратное планирование GPU и отключает энергосберегающее ограничение частоты CPU.",
            ["hardware_gpu_scheduling", "disable_power_throttling"],
            "Умеренные настройки: HAGS помогает не на всех GPU, а отключение Power Throttling повышает энергопотребление. Нужна перезагрузка; сравните результат до/после."),
    ];

    public static IReadOnlyList<TweakItem> Resolve(GameProfile profile, IReadOnlyList<TweakItem> catalog)
        => profile.TweakIds
            .Select(id => catalog.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.Ordinal)))
            .Where(t => t is not null)
            .Cast<TweakItem>()
            .ToList();

    public static GameProfileStatus Evaluate(GameProfile profile, IReadOnlyList<TweakItem> catalog,
        Func<TweakItem, bool> isApplied)
    {
        var resolved = Resolve(profile, catalog);
        return new GameProfileStatus(resolved.Count(isApplied), resolved.Count);
    }
}
