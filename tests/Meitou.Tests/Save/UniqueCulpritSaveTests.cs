using Meitou.Data.Fcs;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Saving;
using Meitou.Tests.Simulation;
using SimWorld = Meitou.Simulation.World;

namespace Meitou.Tests.Save;

/// <summary>
/// Whose deed a saved unique's capture is when the save names no faction for it, as the original's never do (docs/simulation.md "Campaigns",
/// world states; #4978).
/// </summary>
public class UniqueCulpritSaveTests
{
    /// <summary>
    /// The other clan of the save: none, one that was dissolved, or one that lives.
    /// </summary>
    public enum OtherClan { None, Dissolved, Living }

    [Theory]
    [InlineData(OtherClan.None, true)]
    [InlineData(OtherClan.Dissolved, true)]
    [InlineData(OtherClan.Living, false)]
    public void A_capture_without_a_named_faction_is_the_players_while_no_clan_lives_in_the_save(OtherClan other, bool counts)
    {
        // Chief is unique; the state holds while he is alive, as a raid's own condition does.
        var chief = SyntheticTown.Rec("7-t", FcsRecordType.Character, "Chief");
        chief.Bools["unique"] = true;
        var alive = SyntheticTown.Rec("91-t", FcsRecordType.WorldEventState, "Chief is alive");
        alive.References["NPC is"] = [SyntheticTown.Ref("7-t", (int)UniqueState.Alive)];
        var data = SyntheticTown.Data(SyntheticTown.Database(extra: [chief, alive]));
        var save = SaveCapture.PrepareBase(data, null, new SaveCaptureOptions()).Game;
        new SavedUnique("7-t", (int)UniqueState.Imprisoned, true, Hand.Null).Append(save.Camera.Record);
        if (other != OtherClan.None)
        {
            save.Clans = new SaveClans();
            save.Clans.Clans.Add(new SaveClan { Id = "clan_1", Name = "Others", Dissolved = other == OtherClan.Dissolved });
        }

        var walk = new OpenGroundWalkability(SyntheticTown.Ground);
        using var world = new SimWorld(new WorldSettings { Seed = 5, PublishSnapshots = false }, walk,
            SyntheticTown.Standard(data, walk, StandardParts.Population | StandardParts.Player).Systems);
        SaveLoader.Load(world, save, data);
        int player = world.Player.Faction;
        var states = new WorldStates(data.Db, data.Relations);
        states.Refresh(world.Uniques, player, null, null, clans: true);

        Assert.Equal(counts ? player : -1, world.Uniques.Find("7-t")!.ResponsibleFaction);
        Assert.Equal(!counts, states.IsTrue("91-t", player));
    }
}
