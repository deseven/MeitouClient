using Meitou.Simulation.Player;

namespace Meitou.Simulation.Population;

/// <summary>
/// The Clans force multiplier shared by campaign recruitment and the Plots tab. A raid drafts whole squads against this target.
/// </summary>
internal static class RaidStrength
{
    /// <summary>
    /// Each extra outpost or tier adds this fraction of the server's base raid size.
    /// </summary>
    internal const float Step = 0.5f;

    /// <summary>
    /// The first outpost costs nothing extra. Five or more request triple strength.
    /// </summary>
    internal const int OutpostLimit = 5;

    /// <summary>
    /// Combined scaling stops after eight steps, even when the clan has enough outposts to reach the cap at tier zero.
    /// </summary>
    const int CombinedSteps = 8;

    /// <summary>
    /// Stop counting once further outposts cannot affect any target, including an undeveloped one.
    /// </summary>
    internal static int CountLimit(RaidScaling rule) => rule == RaidScaling.Combined ? CombinedSteps + 1 : OutpostLimit;

    /// <summary>
    /// The active rule, including an explicit Off. Other modes have no Clans raid rule.
    /// </summary>
    internal static RaidScaling? Rule(World world) =>
        world.Players.Mode == PlayerMode.FreeClans ? world.Settings.Server?.RaidScaling : null;

    /// <summary>
    /// Scale the normal recruitment target by the clan's holdings, the target's tier or both.
    /// </summary>
    internal static float Multiplier(RaidScaling rule, int outposts, int tier)
    {
        int extra = Math.Clamp(outposts, 1, CountLimit(rule)) - 1;
        int steps = rule switch
        {
            RaidScaling.Outposts => extra,
            RaidScaling.Tier => tier,
            RaidScaling.Combined => Math.Min(CombinedSteps, extra + tier),
            _ => 0,
        };

        return 1 + Step * steps;
    }
}
