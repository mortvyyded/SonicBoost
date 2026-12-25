using SonicBoost.Core.Gaming;
using SonicBoost.Core.Tweaks;
using Xunit;

namespace SonicBoost.Tests;

public class ProfileStatusTests
{
    [Fact]
    public void EvaluatesOnlyCurrentlyMatchingTweaks()
    {
        var catalog = TweakDefinitions.All();
        var profile = GameProfileCatalog.All()[0];
        var first = profile.TweakIds[0];

        var applied = GameProfileCatalog.Evaluate(profile, catalog, _ => true);
        Assert.Equal(profile.TweakIds.Count, applied.TotalCount);
        Assert.Equal(profile.TweakIds.Count, applied.AppliedCount);
        Assert.True(applied.IsApplied);
        Assert.False(applied.IsPartiallyApplied);

        var partial = GameProfileCatalog.Evaluate(profile, catalog, tweak => tweak.Id == first);
        Assert.Equal(1, partial.AppliedCount);
        Assert.Equal(profile.TweakIds.Count, partial.TotalCount);
        Assert.False(partial.IsApplied);
        Assert.True(partial.IsPartiallyApplied);

        var missing = GameProfileCatalog.Evaluate(profile, catalog, _ => false);
        Assert.Equal(0, missing.AppliedCount);
        Assert.False(missing.IsApplied);
        Assert.False(missing.IsPartiallyApplied);
    }

    [Fact]
    public void CountsResolvedTweakIdsOnly()
    {
        var catalog = TweakDefinitions.All();
        var profile = new GameProfile("custom", "Custom", "Description", ["disable_game_bar", "unknown-tweak"], "");

        var status = GameProfileCatalog.Evaluate(profile, catalog, _ => true);

        Assert.Equal(1, status.TotalCount);
        Assert.True(status.IsApplied);
    }
}
