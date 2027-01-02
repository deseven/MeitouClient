using System.Diagnostics;
using Meitou.Data;
using Meitou.Simulation;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Replication.Protocol;
using static Meitou.Game.Host.Replica.InventoryGridHelper;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Shows a conversation before the server replies. Only a confirmed prompt can send a choice by index.
/// </summary>
sealed class DialogueEcho
{
    #region Turns

    /// <summary>
    /// The sent command's original prompt (null on opening), choice (-1 for open or close), predicted answer and acknowledgement.
    /// </summary>
    sealed record Pending(ConversationView? Prompt, int Index, ConversationView? Preview, uint Ping, long SentAt, bool Interrupt = false);

    /// <summary>
    /// Confirmed answers for this seat.
    /// </summary>
    readonly DialogueMemory _memory = new();

    /// <summary>
    /// The command in flight, if any.
    /// </summary>
    Pending? _pending;

    /// <summary>
    /// Choice pressed against a preview. Discarded unless that exact prompt arrives.
    /// </summary>
    DialogueChoice? _buffered;

    /// <summary>
    /// The local view, including the waiting state after a button press. Null for a predicted close.
    /// </summary>
    ConversationView? _shown;

    /// <summary>
    /// The selected player line while awaiting the next prompt. The panel draws it without a button.
    /// </summary>
    public string? Reply { get; private set; }

    /// <summary>
    /// Whether this view is speculative. Mod callbacks run only against confirmed prompts.
    /// </summary>
    public bool Predicting(ConversationView talk) => ReferenceEquals(_shown, talk);

    /// <summary>
    /// The conversation to show on top of the fast-tracked server frame.
    /// </summary>
    public ConversationView? Apply(ConversationView? live) => _pending is null ? live : _shown;

    /// <summary>
    /// Reject duplicate or stale clicks and hold one early response until the server agrees on the choices.
    /// </summary>
    public bool CanSend(DialogueChoice choice, ConversationView? talk, ConversationView? live)
    {
        if (talk is null || (uint)choice.Index >= (uint)talk.Choices.Count) return false;
        if (_pending is null) return DialogueMemory.SameTurn(talk, live);
        if (!Predicting(talk) || _buffered is not null) return false;

        _buffered = choice;
        ShowReply(talk, choice.Index);
        return false;
    }

    /// <summary>
    /// Echo a choice sent for the current confirmed turn.
    /// </summary>
    public void Choose(ConversationView prompt, int index, uint ping)
    {
        var answer = _memory.Answer(prompt, index);
        if (answer is not null) answer = answer with { PlayerMoney = prompt.PlayerMoney };

        Begin(new Pending(prompt, index, answer, ping, Stopwatch.GetTimestamp()));
        if (answer is null) ShowReply(prompt, index);
    }

    /// <summary>
    /// Remove actionable choices immediately. The engine's sole Leave option closes the panel like Esc.
    /// </summary>
    void ShowReply(ConversationView prompt, int index)
    {
        string text = prompt.Choices[index];
        if (prompt.Choices.Count == 1 && (text == DialogueSystem.LeaveChoice || text == Loc.Tr(DialogueSystem.LeaveChoice)))
        {
            _shown = null;
            return;
        }

        Reply = text;
        _shown = prompt with { Choices = [] };
    }

    /// <summary>
    /// Closing also cancels a buffered reply.
    /// </summary>
    public void Close(uint ping) => Begin(new Pending(null, -1, null, ping, Stopwatch.GetTimestamp()));

    /// <summary>
    /// Switch the displayed turn and release the previous input.
    /// </summary>
    void Begin(Pending? pending)
    {
        _walk = null;
        _pending = pending;
        _shown = pending?.Preview;
        _buffered = null;
        Reply = null;
    }

    /// <summary>
    /// Prefer a changed authoritative prompt immediately, including while paused. An unchanged prompt wins after acknowledgement or timeout.
    /// </summary>
    public bool Settle(ReplicaFrame frame, ReplicaPings pings, double timeout, out DialogueChoice? send)
    {
        send = null;
        var live = frame.Current.Conversation;
        if (_walk is { } walk) return Approach(walk, frame, pings, timeout);
        if (_pending is not { } pending) return false;

        bool opening = pending.Prompt is null && pending.Preview is not null;
        bool closing = pending.Prompt is null && pending.Preview is null;
        bool changed = !closing && !DialogueMemory.SameTurn(pending.Prompt, live);
        int margin = opening ? InteractionEcho.OpenAckMargin : SeatEcho.AckMargin;
        if (!changed && !SeatEcho.Applied(pending.Ping, pending.SentAt, frame.Tick, pings, timeout, margin)) return false;

        if (opening && !pending.Interrupt && pending.Preview is { } greeting)
            _memory.RememberOpening(greeting.Npc, greeting.Player, live);
        else if (pending.Prompt is { } prompt) _memory.RememberAnswer(prompt, pending.Index, live);

        if (changed && _buffered is not null && live is not null && DialogueMemory.SameTurn(pending.Preview, live)
            && Stopwatch.GetElapsedTime(pending.SentAt).TotalSeconds <= timeout)
            send = _buffered with { Tick = frame.Tick };

        Begin(null);
        return true;
    }

    /// <summary>
    /// No pending input or remembered conversation follows the seat into a different world or faction.
    /// </summary>
    public void Clear()
    {
        Begin(null);
        _memory.Clear();
    }

    #endregion

    #region Talk orders

    /// <summary>
    /// A walk to a conversation. Check each received frame at most once.
    /// </summary>
    sealed record Walk(TalkOrder Order, uint Ping, long SentAt, bool Interrupt)
    {
        /// <summary>
        /// Last server frame checked for arrival.
        /// </summary>
        public long Sequence = -1;
    }

    /// <summary>
    /// An outstanding unqueued Talk order outside immediate reach.
    /// </summary>
    Walk? _walk;

    /// <summary>
    /// A replacement order or stop cancels the anticipated walk-up.
    /// </summary>
    public void CancelWalk() => _walk = null;

    /// <summary>
    /// Open immediately in reach, otherwise track this order until the talker approaches.
    /// </summary>
    public void Talk(TalkOrder order, uint ping, WorldSnapshot shown, GameDatabase? db)
    {
        if (order.Queued || shown.Conversation is not null) return;

        var talker = CharacterOf(shown, order.Talker);
        var target = CharacterOf(shown, order.Target);
        if (talker is null || target is null) return;
        if (!talker.IsPlayer || talker.Faction != shown.Viewer.Faction || talker.Down) return;
        if (target.IsPlayer || target.Down || (!target.CanTalk && !target.WantsToTalk)) return;
        if (db?.Find(talker.RecordId)?.GetBool("dumb") == true) return;

        Begin(null);
        if (InteractionEcho.InTalkRange(talker.Position, talker.Path.Count == 0, target))
            Open(talker, target, shown, ping);
        else
            _walk = new Walk(order, ping, Stopwatch.GetTimestamp(), target.WantsToTalk);
    }

    /// <summary>
    /// Once the server shows the Talk task, anticipate one approach step from its last displacement. Never move the character locally.
    /// </summary>
    bool Approach(Walk walk, ReplicaFrame frame, ReplicaPings pings, double timeout)
    {
        var snapshot = frame.Current;
        if (snapshot.Conversation is { } live)
        {
            if (!walk.Interrupt) _memory.RememberOpening(walk.Order.Target, walk.Order.Talker, live);

            _walk = null;
            return false;
        }

        if (walk.Sequence == frame.Sequence) return false;
        walk.Sequence = frame.Sequence;

        var talker = CharacterOf(snapshot, walk.Order.Talker);
        if (talker is not { Task: CharacterTask.Talk, Down: false })
        {
            if (SeatEcho.Applied(walk.Ping, walk.SentAt, frame.Tick, pings, timeout, InteractionEcho.OpenAckMargin)) _walk = null;
            return false;
        }

        var target = CharacterOf(snapshot, walk.Order.Target);
        if (target is null || target.IsPlayer || target.Down) return false;
        if (CharacterOf(frame.Previous, talker.Id) is not { Task: CharacterTask.Talk } before) return false;

        var step = talker.Position - before.Position;
        if (snapshot.Clock.IsPaused || frame.Tick <= frame.Previous.Tick) return false;
        float distanceSquared = step.LengthSquared();
        if (distanceSquared == 0 || distanceSquared > DialogueSystem.TalkReach * DialogueSystem.TalkReach) return false;
        if (!InteractionEcho.InTalkRange(talker.Position + step, false, target)) return false;

        // The order's original ping may be long past. Give the predicted arrival its own timeout.
        Open(talker, target, snapshot, 0);
        return true;
    }

    /// <summary>
    /// Interrupts have their own dialogue trees. Show the participants while waiting for an unknown greeting.
    /// </summary>
    void Open(CharacterSnapshot talker, CharacterSnapshot target, WorldSnapshot snapshot, uint ping)
    {
        var greeting = target.WantsToTalk ? null : _memory.Opening(target.Id, talker.Id);
        long money = snapshot.Viewer.Money;
        var view = greeting is null
            ? new ConversationView(target.Id, talker.Id, target.Id, target.Name, talker.Name, "…", [], [], money) { PlayerStarted = true }
            : greeting with { PlayerMoney = money };

        Begin(new Pending(null, -1, view, ping, Stopwatch.GetTimestamp(), target.WantsToTalk));
    }

    #endregion
}
