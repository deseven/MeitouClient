using Meitou.Game.Rendering.Gpu;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Session;

namespace Meitou.Game.Multiplayer;

/// <summary>
/// Onboarding slides shown beside the server's MOTD when joining a Clans server (<see cref="MotdPrompt"/>, <see cref="MeitouMotdWindow"/>):
/// each slide pairs an embedded in-game screenshot with a title and short description covering one headline Clans feature.
/// </summary>
static class ClansGuideSlides
{
    #region Catalogue

    /// <summary>
    /// Texture-name prefix in <see cref="UiTextureStore"/> for Clans guide screenshots.
    /// </summary>
    public const string TexturePrefix = "meitou:clans-guide:";

    /// <summary>
    /// One slide in the Clans mode guide.
    /// </summary>
    /// <param name="Id">Stable slide identifier.</param>
    /// <param name="ResourceName">Embedded resource name in <c>Meitou.Game</c>.</param>
    /// <param name="TextureKey">Texture key in <see cref="UiTextureStore"/>.</param>
    /// <param name="Title">Localised slide heading.</param>
    /// <param name="Description">Localised slide body shown below the screenshot.</param>
    /// <param name="WikiPath">Relative Kenshi Wiki subpage path and section anchor for this slide.</param>
    public readonly record struct Slide(string Id, string ResourceName, string TextureKey, string Title, string Description, string WikiPath);

    /// <summary>
    /// Static slide resource metadata (order matches the slides returned by <see cref="Build"/>).
    /// </summary>
    static readonly (string Id, string ResourceName, string TextureKey, string WikiPath)[] SlideAssets =
    [
        ("clans", "clans-slide-clans.jpg", TexturePrefix + "clans",
            BrowserLink.KenshiWikiMultiplayerPath + "#clans-ranks-and-squad-control"),
        ("market", "clans-slide-market.jpg", TexturePrefix + "market",
            BrowserLink.KenshiWikiMultiplayerPath + "#barter-trade-player-shops-and-the-market-tab"),
        ("property", "clans-slide-property.jpg", TexturePrefix + "property",
            BrowserLink.KenshiWikiMultiplayerPath + "#property-transfers-renting-eminent-domain-and-inns"),
        ("outposts", "clans-slide-outposts.jpg", TexturePrefix + "outposts",
            BrowserLink.KenshiWikiMultiplayerPath + "#outpost-founding-and-upkeep"),
        ("expiry", "clans-slide-renting.jpg", TexturePrefix + "expiry",
            BrowserLink.KenshiWikiMultiplayerPath + "#dissolved-clans-and-claiming-ruins"),
        ("pvp", "clans-slide-pvp.jpg", TexturePrefix + "pvp",
            BrowserLink.KenshiWikiMultiplayerPath + "#coalitions-diplomacy-pvp-and-boss-loot"),
        ("bossloot", "clans-slide-bossloot.jpg", TexturePrefix + "bossloot",
            BrowserLink.KenshiWikiMultiplayerPath + "#boss-loot-claims"),
        ("chat", "clans-slide-chat.jpg", TexturePrefix + "chat",
            BrowserLink.KenshiWikiMultiplayerPath + "#chat-proximity-voice-map-sharing-and-unstuck"),
        ("rules", "clans-slide-rules.jpg", TexturePrefix + "rules",
            BrowserLink.KenshiWikiMultiplayerPath + "#common-optional-server-rules"),
        ("recovery", "clans-slide-recovery.jpg", TexturePrefix + "recovery",
            BrowserLink.KenshiWikiMultiplayerPath + "#joining-character-creation-and-restarting"),
    ];

    /// <summary>
    /// Builds the ordered Clans mode guide slides tailored to the server's active <paramref name="rules"/>.
    /// </summary>
    public static IReadOnlyList<Slide> Build(WorldRules rules)
    {
        int cap = rules.CharactersPerPlayer > 0 ? rules.CharactersPerPlayer : ServerScaling.DefaultCharactersPerPlayer;

        return
        [
            MakeSlide(0, Loc.Tr("Factions & Squads"),
                Loc.Tr("Each player leads their own faction ({1} characters per player on this server). Use the Members tab under Faction to invite players into your faction (sharing Cats, bases, research, and squads with per-squad control), promote leaders, or split off into a new faction.", cap)),
            MakeSlide(1, Loc.Tr("Trade, Shops & Market"),
                Loc.Tr("Right-click another player to barter Cats and items directly. Build a Shop Counter with linked Shop Stock and a Shop Sign to sell or post Buy Orders, and browse worldwide shops, orders, and listings in the Market tab. Servers may expire idle orders, hide unfunded ones, or cap NPC prices.")),
            MakeSlide(2, Loc.Tr("Renting & Property"),
                PropertyGuide(rules)),
            MakeSlide(3, Loc.Tr("Outposts & Upkeep"),
                OutpostsGuide(rules)),
            MakeSlide(4, Loc.Tr("Expiry & Ruins"),
                Loc.Tr("Standalone camp items, standalone furniture outside buildings or outposts, and empty build plans expire after 72 in-game hours once vacant, including containers and their contents. Dissolved faction ruins expire after 72 real hours if unclaimed, empty outposts are removed, and servers can auto-dismantle inactive solo factions' buildings into a claimable stash.")),
            MakeSlide(5, Loc.Tr("Allies, Coalitions & PvP"),
                Loc.Tr("Separate factions keep their own Cats, bases, and research. Offer a permanent Alliance in Relations for lasting cooperation, Ally-tier access, and allied map pins; or form a temporary Coalition for multi-faction groups with Coalition chat (/c), live map pips, Alt+drag world pings, Coalition-tier access, and shared boss loot claims. Both pull into wars together (Mutual War needs both sides; PvP zones allow open combat). Right-click a friendly player to spar or offer a consensual pick-up.")),
            MakeSlide(6, Loc.Tr("Bosses"),
                Loc.Tr("By default, one fighter at a time attacks a boss in melee and bosses leash at 500 m from home. Deal over half the damage as a faction or Coalition for temporary exclusive loot and carry rights. Servers can adjust slots, leash, guards, respawns, re-gearing, and stealth-KO protection.")),
            MakeSlide(7, Loc.Tr("Chat, Channels & Proximity Voice"),
                Loc.Tr("Switch between Global, Faction, Coalition, Local, and custom channels, mention players with @name, or share map pins; servers can allow Global opt-out and highlight Meitou-weapon carriers. Proximity voice carries nearby speech with distance falloff; use /players to mute anyone.")),
            MakeSlide(8, Loc.Tr("Offline & World Rules"),
                Loc.Tr("On logout, characters leave at once in towns or your base, or after a combat timer elsewhere; servers can freeze offline factions, block offline raids and wars, and open offline cages. Game speed is voted, cameras default to faction leash, and servers can enable town recovery, daily restock, per-player vendor Cats, learn-in-place blueprints, and loot or nest respawns.")),
            MakeSlide(9, Loc.Tr("Unstuck & Faction Restart"),
                Loc.Tr("Type /unstuck in chat to move selected characters out of terrain or another player's outpost to the nearest safe spot. If wiped out or starting over, use Restart in the pause menu to found a fresh faction.")),
        ];
    }

    /// <summary>
    /// Pair localised copy with the corresponding catalogue entry.
    /// </summary>
    static Slide MakeSlide(int index, string title, string description)
    {
        var asset = SlideAssets[index];

        return new Slide(asset.Id, asset.ResourceName, asset.TextureKey, title, description, asset.WikiPath);
    }

    /// <summary>
    /// Show enabled city charges and refunds first, using the connected server's rates.
    /// </summary>
    static string PropertyGuide(WorldRules rules)
    {
        var lines = new List<string>(3);
        if (rules.TownPropertyUpkeepPercent > 0)
            lines.Add(Loc.Tr("Houses in NPC towns cost {1,num}% of their assessed value per game day in upkeep while online.", rules.TownPropertyUpkeepPercent));

        if (rules.TownHouseBuybackPercent > 0)
            lines.Add(Loc.Tr("In Properties, sell a house back to the city for {1,num}% of its current city price.", rules.TownHouseBuybackPercent));

        lines.Add(Loc.Tr("List town houses, outpost plots, or inn beds and chests for daily rent, set four-tier building access, or click Give to transfer property. Inactive city houses and empty outposts can be reclaimed, and servers may cap houses per town or block road building."));

        return string.Join("\n\n", lines);
    }

    /// <summary>
    /// Quote the server's schedule and use the settlement calculation for a mixed-tier clan.
    /// </summary>
    static string OutpostsGuide(WorldRules rules)
    {
        if (rules.OutpostUpkeep is not { } prices) return Loc.Tr("Only hired guards cost upkeep at outposts.");

        long daily = prices.Daily(3, 4, PlayerMode.FreeClans);
        for (int i = 0; i < 4; i++) daily += prices.Daily(0, i, PlayerMode.FreeClans);

        var lines = new List<string>(4);
        if (rules.OutpostFounding is { } founding)
        {
            lines.Add(Loc.Tr("Founding fees (1st/2nd/3rd/4th and later): {1,num}/{2,num}/{3,num}/{4,num} cats.",
                founding.Founding(0), founding.Founding(1), founding.Founding(2), founding.Founding(3)));
        }

        lines.Add(Ui.UpkeepEstimate.Schedule(prices));
        lines.Add(Loc.Tr("By default, upkeep is due at midnight each in-game day. If your whole clan is offline, you pay nothing and owe nothing later."));
        lines.Add(Loc.Tr("Four tier 0 outposts and one tier 3 cost {1,num} cats/day before guard wages. See Plots → Fee ledger.", daily));
        return string.Join("\n", lines);
    }

    #endregion

    #region Textures

    /// <summary>
    /// Uploads <paramref name="slide"/>'s embedded screenshot into <paramref name="textures"/> once (no-op when already uploaded or without a texture
    /// store).
    /// </summary>
    public static void EnsureImage(UiTextureStore? textures, Slide slide) =>
        textures?.EnsureEmbeddedImage(slide.TextureKey, slide.ResourceName, srgb: false);

    /// <summary>
    /// Uploads every embedded slide screenshot into <paramref name="textures"/> once (no-op when already uploaded or without a texture store).
    /// </summary>
    public static void EnsureImages(UiTextureStore? textures)
    {
        if (textures is null) return;

        foreach (var (_, resource, key, _) in SlideAssets)
            textures.EnsureEmbeddedImage(key, resource, srgb: false);
    }

    /// <summary>
    /// Resolves <paramref name="textureKey"/> in <paramref name="textures"/> to its sampled GPU texture and pixel size.
    /// </summary>
    public static (SampledTexture Sampled, int Width, int Height)? TextureOf(UiTextureStore? textures, string textureKey) =>
        textures?.TryGetTextureSampled(textureKey);

    #endregion
}
