using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace Meitou.Game.Ui;

/// <summary>
/// Meitou's opening of a picked container (the Advanced page's Open containers after lockpicking; docs/game/locks.md "No opening"): once a selected
/// character has picked a container's lock, the interface gives it the order to open the container, as the player's next right click would. Nothing
/// opens in a fight, over another window, or for a character the player has given another order since.
/// </summary>
sealed class PickedContainers(PlayerInterface player)
{
    /// <summary>
    /// The characters last ordered to pick one container's lock, and those of them at work on it when it was last seen locked.
    /// </summary>
    sealed class Pick(IEnumerable<CharacterId> ordered)
    {
        /// <summary>
        /// The characters whose last order this pick is.
        /// </summary>
        public readonly HashSet<CharacterId> Ordered = [.. ordered];

        /// <summary>
        /// The ones picking, no longer walking there, in the last snapshot with the lock closed.
        /// </summary>
        public IReadOnlyList<CharacterId> AtWork = [];
    }

    /// <summary>
    /// Whether picked containers open (off: as in the original, the player opens them).
    /// </summary>
    internal bool Enabled
    {
        get => _enabled;
        set
        {
            _enabled = value;
            if (!value) _picks.Clear();
        }
    }

    /// <summary>
    /// Backing field for <see cref="Enabled"/>.
    /// </summary>
    bool _enabled;

    /// <summary>
    /// The picks under way, by container.
    /// </summary>
    readonly Dictionary<string, Pick> _picks = new(StringComparer.Ordinal);

    /// <summary>
    /// The snapshot <see cref="Update"/> last looked at.
    /// </summary>
    WorldSnapshot? _seen;

    /// <summary>
    /// Follows an order the player gives: a character's earlier pick no longer counts, one with more orders queued after it neither (opening would
    /// drop them), and a pick of a locked container starts.
    /// </summary>
    internal void Ordered(SimCommand command)
    {
        if (!Enabled || OrderGiver.Ordered(command) is not { } named) return;

        var characters = named.Count > 0 ? named : player.SelectedIds();
        foreach (var (id, pick) in _picks)
        {
            pick.Ordered.ExceptWith(characters);
            if (pick.Ordered.Count == 0) _picks.Remove(id);
        }

        if (command is OpenContainerOrder { Alt: true, Queued: false } open
            && Find(player.Session.CurrentSnapshot, open.Fixture) is { Locked: true } spot
            && spot.Owner != player.Viewer.Faction)
        {
            if (_picks.TryGetValue(open.Fixture, out var existing))
                existing.Ordered.UnionWith(characters);
            else
                _picks[open.Fixture] = new Pick(characters);
        }
    }

    /// <summary>
    /// Once a frame: a container whose lock is open now opens for those who picked it.
    /// </summary>
    internal void Update()
    {
        var snapshot = player.Session.CurrentSnapshot;
        if (!Enabled || _picks.Count == 0 || ReferenceEquals(snapshot, _seen)) return;

        _seen = snapshot;
        foreach (var (id, pick) in _picks)
        {
            var container = Find(snapshot, id);
            if (container is { Locked: true })
            {
                pick.AtWork = [.. snapshot.Characters.Where(c => pick.Ordered.Contains(c.Id) && AtLock(c)).Select(c => c.Id)];
                continue;
            }

            _picks.Remove(id);
            if (container is null || !MayOpen(snapshot, pick)) continue;

            Open(id, pick);
            return;   // one window at a time; the order has changed the picks
        }
    }

    /// <summary>
    /// Drops the picks: the world they belonged to is gone.
    /// </summary>
    internal void Reset()
    {
        _picks.Clear();
        _seen = null;
    }

    /// <summary>
    /// Whether the picked container opens: a picker is still selected, none of the selection fights or is attacked, and no other window is open.
    /// </summary>
    bool MayOpen(WorldSnapshot snapshot, Pick pick)
    {
        var selected = player.SelectedIds();
        if (!pick.AtWork.Any(id => pick.Ordered.Contains(id) && selected.Contains(id))) return false;
        if (snapshot.Characters.Any(c => selected.Contains(c.Id) && InFight(c))) return false;

        return snapshot.OpenContainer is null && snapshot.OpenLoot.IsNone && snapshot.Trade is null && snapshot.Conversation is null
            && !player.Build.Active;
    }

    /// <summary>
    /// Gives the selected pickers the order to open the container; the world sends the nearest.
    /// </summary>
    void Open(string id, Pick pick)
    {
        var selected = player.SelectedIds();
        List<CharacterId> openers = [.. pick.AtWork.Where(c => pick.Ordered.Contains(c) && selected.Contains(c))];

        // As the menu's Loot row (ContextMenuWindow.OpenContainer): also one whose window was closed before, and with Alt a shop's.
        player.Production.ClosedMachine = null;
        player.Say(new OpenContainerOrder(openers, id, Alt: true) { Tick = player.Session.CommandTick });
    }

    /// <summary>
    /// The container <paramref name="id"/> in <paramref name="snapshot"/>; null when it is not there.
    /// </summary>
    static Simulation.Locks.ContainerSpot? Find(WorldSnapshot snapshot, string id) => snapshot.Containers.FirstOrDefault(c => c.Id == id);

    /// <summary>
    /// Whether the character works a lock where it stands.
    /// </summary>
    static bool AtLock(CharacterSnapshot c) => c.PickingLock && c.Task != CharacterTask.GoTo;

    /// <summary>
    /// Whether the character fights, has its weapon out for a fight, or is the target of one.
    /// </summary>
    static bool InFight(CharacterSnapshot c) => c.InCombat || c.CombatMode || c.Threatened;
}
