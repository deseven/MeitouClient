using System.Diagnostics;
using Meitou.Data;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Trading;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Dialogue and trade window prediction on a replica. Both interactions share the same approach distance and arrival margin.
/// </summary>
sealed class InteractionEcho
{
    #region Pending

    /// <summary>
    /// Extra tick margin for <see cref="TalkOrder"/> and <see cref="OpenTrade"/> openings, which enqueue order 12 on one server tick and arrive on
    /// the next (<see cref="PlayerTalks"/>). Valid openings yield immediately once the server's real view arrives.
    /// </summary>
    internal const int OpenAckMargin = 3;

    /// <summary>
    /// Default shop stock grid width and height used for a predicted trade opening with a trader not yet seen in this session.
    /// </summary>
    const int DefaultStockSize = 10;

    /// <summary>
    /// Predicted trade opening override (trade closing is echoed by <see cref="InventoryEcho"/>).
    /// </summary>
    sealed record TradeOpenOverride(TradeView Trade, uint Ping, long SentAt);

    /// <summary>
    /// Predicted <see cref="CloseCharacterTrade"/> override.
    /// </summary>
    sealed record CharacterTradeCloseOverride(uint Ping, long SentAt);

    /// <summary>
    /// Pending trade opening override, if any.
    /// </summary>
    TradeOpenOverride? _tradeOpen;

    /// <summary>
    /// Pending character trade close override, if any.
    /// </summary>
    CharacterTradeCloseOverride? _characterTradeClosed;

    /// <summary>
    /// Local conversation and its recent answers.
    /// </summary>
    public DialogueEcho Dialogue { get; } = new();

    /// <summary>
    /// Game records used to rule out talkers marked dumb.
    /// </summary>
    public Func<GameDatabase?>? Database { get; set; }

    /// <summary>
    /// Conversation and trade commands handled locally.
    /// </summary>
    public static bool Echoes(SimCommand command) => command is TalkOrder or DialogueChoice or EndConversation
        or OpenTrade or CloseTrade or CloseCharacterTrade;

    /// <summary>
    /// Records the local prediction for <paramref name="command"/> against <paramref name="shown"/> and <paramref name="details"/>.
    /// Returns whether the shown state changed.
    /// </summary>
    public bool Add(SimCommand command, uint ping, WorldSnapshot shown, SeatDetailMemory details)
    {
        switch (command)
        {
            case TalkOrder talk:
                Dialogue.Talk(talk, ping, shown, Database?.Invoke());
                return true;
            case DialogueChoice choice when shown.Conversation is { } prompt:
                Dialogue.Choose(prompt, choice.Index, ping);
                return true;
            case EndConversation:
                Dialogue.Close(ping);
                return true;
        }

        long now = Stopwatch.GetTimestamp();
        return command switch
        {
            OpenTrade trade => ApplyOpenTrade(trade, ping, now, shown, details),
            CloseTrade => ClearTradeOpen(),
            CloseCharacterTrade => ApplyCloseCharacterTrade(ping, now, shown),
            _ => false,
        };
    }

    /// <summary>
    /// Drops settled overrides against the newest arrived snapshot <paramref name="newest"/> and <paramref name="fastTick"/>.
    /// Predicted openings yield immediately as soon as the server's real view arrives.
    /// </summary>
    public bool Settle(long fastTick, WorldSnapshot newest, ReplicaPings pings, double timeoutSeconds)
    {
        bool changed = false;

        if (_tradeOpen is { } trade)
        {
            bool arrived = newest.Trade is { } live && live.Trader == trade.Trade.Trader;
            bool diverted = newest.Conversation is not null;
            if (arrived || diverted || SeatEcho.Applied(trade.Ping, trade.SentAt, fastTick, pings, timeoutSeconds, OpenAckMargin))
            {
                _tradeOpen = null;
                changed = true;
            }
        }

        if (_characterTradeClosed is { } closed && SeatEcho.Applied(closed.Ping, closed.SentAt, fastTick, pings, timeoutSeconds))
        {
            _characterTradeClosed = null;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Clears all pending dialogue and trade overrides (new world or resync).
    /// </summary>
    public void Clear()
    {
        Dialogue.Clear();
        _tradeOpen = null;
        _characterTradeClosed = null;
    }

    /// <summary>
    /// Include the target's scaled race footprint when its appearance is available.
    /// </summary>
    internal static bool InTalkRange(System.Numerics.Vector3 from, bool stopped, CharacterSnapshot target)
    {
        float radius = target.Appearance is { } look ? RaceData.FootprintOf(look.Race) * target.Scale : 0;
        return DialogueSystem.WithinReach(from, target.Position, radius, stopped);
    }

    #endregion

    #region Showing

    /// <summary>
    /// Patches <paramref name="snapshot"/> with any pending dialogue or trade open/close overrides. Predicted openings never overwrite a real view
    /// that has already arrived from the server.
    /// </summary>
    public WorldSnapshot Apply(WorldSnapshot snapshot)
    {
        var conversation = Dialogue.Apply(snapshot.Conversation);

        var trade = snapshot.Trade;
        if (_tradeOpen is { } open && conversation is null && (trade is null || trade.Trader != open.Trade.Trader))
            trade = open.Trade;

        var characterTrade = _characterTradeClosed is not null ? null : snapshot.CharacterTrade;

        if (ReferenceEquals(conversation, snapshot.Conversation)
            && ReferenceEquals(trade, snapshot.Trade)
            && ReferenceEquals(characterTrade, snapshot.CharacterTrade))
        {
            return snapshot;
        }

        return snapshot with
        {
            Conversation = conversation,
            Trade = trade,
            CharacterTrade = characterTrade,
        };
    }

    #endregion

    #region Commands

    /// <summary>
    /// Predicts opening a trade window immediately when <paramref name="order"/> is unqueued and the customer is already in talk range of a
    /// non-hostile trader. Uses cached grid dimensions from <paramref name="details"/> when available and leaves stock empty until the server's
    /// authoritative <see cref="TradeView"/> arrives.
    /// </summary>
    bool ApplyOpenTrade(OpenTrade order, uint ping, long now, WorldSnapshot shown, SeatDetailMemory details)
    {
        if (order.Queued) return false;

        var customer = InventoryGridHelper.CharacterOf(shown, order.Customer);
        var trader = InventoryGridHelper.CharacterOf(shown, order.Trader);
        if (customer is null || trader is null) return false;
        if (!customer.IsPlayer || customer.Faction != shown.Viewer.Faction || customer.Down) return false;
        if (trader.Down || !trader.IsTrader || trader.HostileToPlayer || trader.FightsPlayer) return false;
        if (trader.IsPlayer && trader.SquadId == customer.SquadId) return false;
        if (!trader.IsPlayer && !trader.TradesWithoutTalk && !trader.CanTalkAsCustomer && !trader.CanTalk) return false;
        if (!InTalkRange(customer.Position, customer.Path.Count == 0, trader)) return false;

        var cached = details.TradeOf(trader.Id);
        var view = new TradeView(
            customer.Id,
            trader.Id,
            trader.Name,
            cached?.ShopMoney ?? 0,
            shown.Viewer.Money,
            cached?.StockWidth ?? DefaultStockSize,
            cached?.StockHeight ?? DefaultStockSize,
            [],
            [],
            cached?.BuysStolen ?? false,
            cached?.BuysIllegal ?? false)
        {
            HoldsCustomer = true,
            RestockHours = cached?.RestockHours,
        };
        _tradeOpen = new TradeOpenOverride(view, ping, now);
        return true;
    }

    /// <summary>
    /// Drops any pending trade-open prediction when the player closes the trade window before the server responds.
    /// </summary>
    bool ClearTradeOpen()
    {
        if (_tradeOpen is null) return false;

        _tradeOpen = null;
        return true;
    }

    /// <summary>
    /// Predicts closing the character trading window immediately.
    /// </summary>
    bool ApplyCloseCharacterTrade(uint ping, long now, WorldSnapshot shown)
    {
        if (shown.CharacterTrade is null) return false;

        _characterTradeClosed = new CharacterTradeCloseOverride(ping, now);
        return true;
    }

    #endregion
}
