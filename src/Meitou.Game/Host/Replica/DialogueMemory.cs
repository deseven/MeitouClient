using Meitou.Simulation;
using Meitou.Simulation.Dialogue;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Recent server answers for this seat. Only a repeat of the same exchange can preview a reply. Money always comes from the current frame.
/// </summary>
sealed class DialogueMemory
{
    /// <summary>
    /// Bound both the number of remembered turns and the amount of transcript each one can retain.
    /// </summary>
    const int Capacity = 64, MaxLines = 32;

    /// <summary>
    /// The prompt and choice that led to a server view. A null prompt is the opening of a player-initiated conversation.
    /// </summary>
    sealed record Turn(ConversationView? Prompt, int Index, ConversationView Answer);

    /// <summary>
    /// Most recent first. A different answer replaces the old prediction for the same input.
    /// </summary>
    readonly List<Turn> _turns = [];

    /// <summary>
    /// Last confirmed greeting from this NPC to this player.
    /// </summary>
    public ConversationView? Opening(CharacterId npc, CharacterId player) =>
        _turns.Find(t => t.Prompt is null && t.Answer.Npc == npc && t.Answer.Player == player)?.Answer;

    /// <summary>
    /// Last confirmed continuation of this exact line, transcript and choice.
    /// </summary>
    public ConversationView? Answer(ConversationView prompt, int index) =>
        _turns.Find(t => t.Index == index && SameTurn(t.Prompt, prompt))?.Answer;

    /// <summary>
    /// A failed opening invalidates a remembered greeting. Ignore conversations started by someone else.
    /// </summary>
    public void RememberOpening(CharacterId npc, CharacterId player, ConversationView? live)
    {
        _turns.RemoveAll(t => t.Prompt is null && t.Answer.Npc == npc && t.Answer.Player == player);
        if (live is { PlayerStarted: true } && live.Npc == npc && live.Player == player) Remember(new Turn(null, -1, live));
    }

    /// <summary>
    /// Replace the previous answer only if the server extended the transcript. Forget a branch that ended or switched conversations.
    /// </summary>
    public void RememberAnswer(ConversationView prompt, int index, ConversationView? answer)
    {
        _turns.RemoveAll(t => t.Index == index && SameTurn(t.Prompt, prompt));
        if (answer is null || answer.Npc != prompt.Npc || answer.Player != prompt.Player) return;
        if (answer.Log.Count <= prompt.Log.Count || !answer.Log.Take(prompt.Log.Count).SequenceEqual(prompt.Log)) return;

        Remember(new Turn(prompt, index, answer));
    }

    /// <summary>
    /// Keep a bounded history for this seat.
    /// </summary>
    void Remember(Turn turn)
    {
        if (turn.Answer.Log.Count > MaxLines) return;

        if (_turns.Count == Capacity) _turns.RemoveAt(Capacity - 1);
        _turns.Insert(0, turn);
    }

    /// <summary>
    /// Keyframes rebuild unchanged views. A different speaker, line, ordered option list or transcript is a different turn, even in a loop.
    /// </summary>
    public static bool SameTurn(ConversationView? a, ConversationView? b) =>
        ReferenceEquals(a, b) || a is not null && b is not null && a.Npc == b.Npc && a.Player == b.Player && a.PlayerStarted == b.PlayerStarted
        && a.Speaker == b.Speaker && a.SpeakerName == b.SpeakerName && a.PlayerName == b.PlayerName && a.Text == b.Text
        && a.Choices.SequenceEqual(b.Choices) && a.Log.SequenceEqual(b.Log);

    /// <summary>
    /// Forget all conversations upon a world or faction change.
    /// </summary>
    public void Clear() => _turns.Clear();
}
