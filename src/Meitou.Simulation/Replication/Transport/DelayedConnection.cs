using System.Diagnostics;

namespace Meitou.Simulation.Replication.Transport;

/// <summary>
/// Applies simulated latency, jitter and loss to the replica link (docs/replication.md "Responsiveness").
/// Reliable traffic stays ordered. Received datagrams can be lost or pass a delayed reliable message.
/// </summary>
public sealed class DelayedConnection : IConnection
{
    #region Connection

    /// <summary>
    /// The connection the messages really travel on.
    /// </summary>
    readonly IConnection _inner;

    /// <summary>
    /// The conditions imposed.
    /// </summary>
    readonly NetImpairment _conditions;

    /// <summary>
    /// Chooses each message's delay (its own: the two directions run on different threads).
    /// </summary>
    readonly Random _sendRandom = new(), _receiveRandom = new();

    /// <summary>
    /// Ends the sending thread.
    /// </summary>
    volatile bool _stopping;

    /// <summary>
    /// Imposes <paramref name="conditions"/> on <paramref name="inner"/>.
    /// </summary>
    public DelayedConnection(IConnection inner, NetImpairment conditions)
    {
        _inner = inner;
        _conditions = conditions;
        _sender = new Thread(Flush) { IsBackground = true, Name = "Meitou.NetDelay" };
        _sender.Start();
    }

    /// <inheritdoc/>
    public int Id => _inner.Id;

    /// <inheritdoc/>
    public string Remote => _inner.Remote;

    /// <summary>
    /// Transport whose packet counters the diagnostics read.
    /// </summary>
    internal IConnection Inner => _inner;

    /// <summary>
    /// Open while the inner link is, and while delayed messages are still to be taken from it.
    /// </summary>
    public bool IsOpen => _inner.IsOpen || Volatile.Read(ref _heldReceived) > 0;

    /// <inheritdoc/>
    public string? CloseReason => _inner.CloseReason;

    /// <inheritdoc/>
    public bool ClosedByPeer => _inner.ClosedByPeer;

    /// <inheritdoc />
    public string? PeerIdentity => _inner.PeerIdentity;

    /// <inheritdoc/>
    public int QueuedBytes => _inner.QueuedBytes + Volatile.Read(ref _heldSendBytes);

    /// <inheritdoc/>
    public TimeSpan StalledFor => _inner.StalledFor;

    /// <inheritdoc/>
    public long BytesSent => _inner.BytesSent;

    /// <inheritdoc/>
    public long BytesReceived => _inner.BytesReceived;

    /// <inheritdoc/>
    public void Close(string reason) => _inner.Close(reason);

    /// <summary>
    /// Ends the sending thread, drops what is held and closes the inner link.
    /// </summary>
    public void Dispose()
    {
        _stopping = true;
        _sender.Join(TimeSpan.FromSeconds(1));
        lock (_sendGate)
        {
            foreach (var (_, message) in _toSend) message.Dispose();

            _toSend.Clear();
        }

        foreach (var (_, message) in _received) message.Dispose();

        while (_datagrams.TryDequeue(out var datagram, out _)) datagram.Dispose();

        _received.Clear();
        _inner.Dispose();
    }

    /// <summary>
    /// The stopwatch time a message sent or received now is released at, after <paramref name="delayMs"/> and never before <paramref name="last"/>.
    /// </summary>
    static long ReleaseAt(double delayMs, ref long last)
    {
        long due = Math.Max(last, Stopwatch.GetTimestamp() + (long)(delayMs * Stopwatch.Frequency / 1000));
        last = due;
        return due;
    }

    #endregion

    #region Sending

    /// <summary>
    /// The messages sent and the time to put them on the link, in order.
    /// </summary>
    readonly Queue<(long Due, PooledMessage Message)> _toSend = new();

    /// <summary>
    /// Guards <see cref="_toSend"/> and the release time of the last message sent.
    /// </summary>
    readonly Lock _sendGate = new();

    /// <summary>
    /// The release time of the last message sent.
    /// </summary>
    long _lastSendDue;

    /// <summary>
    /// The bytes of the messages in <see cref="_toSend"/>.
    /// </summary>
    int _heldSendBytes;

    /// <summary>
    /// Puts the held messages on the link when they are due.
    /// </summary>
    readonly Thread _sender;

    /// <inheritdoc/>
    public bool TrySend(ReadOnlySpan<byte> message)
    {
        if (!_inner.IsOpen) return false;

        var copy = PooledMessage.Copy(message);
        lock (_sendGate)
        {
            _toSend.Enqueue((ReleaseAt(_conditions.OneWayDelayMs(_sendRandom), ref _lastSendDue), copy));
            Interlocked.Add(ref _heldSendBytes, copy.Length);
        }

        return true;
    }

    /// <summary>
    /// Sends the held messages that are due, until the connection is disposed.
    /// </summary>
    void Flush()
    {
        while (!_stopping)
        {
            while (TakeDue() is { } message) Put(message);

            Thread.Sleep(1);
        }
    }

    /// <summary>
    /// The oldest held message when it is due, else null.
    /// </summary>
    PooledMessage? TakeDue()
    {
        lock (_sendGate)
        {
            if (!_toSend.TryPeek(out var head) || head.Due > Stopwatch.GetTimestamp()) return null;

            _toSend.Dequeue();
            Interlocked.Add(ref _heldSendBytes, -head.Message.Length);
            return head.Message;
        }
    }

    /// <summary>
    /// Puts a due message on the link; one it refuses would break the order the other end relies on, so the link closes.
    /// </summary>
    void Put(PooledMessage message)
    {
        using (message)
        {
            if (!_inner.TrySend(message.Span) && _inner.IsOpen) _inner.Close("the delayed link could not send");
        }
    }

    #endregion

    #region Receiving

    /// <summary>
    /// The messages taken from the link and the time they are shown to the reader, in order (the reader's thread only).
    /// </summary>
    readonly Queue<(long Due, PooledMessage Message)> _received = new();

    /// <summary>
    /// Received voice and motion packets by delivery time, independent of reliable retransmissions.
    /// </summary>
    readonly PriorityQueue<PooledMessage, long> _datagrams = new();

    /// <summary>
    /// The release time of the last message received.
    /// </summary>
    long _lastReceiveDue;

    /// <summary>
    /// Count of held reliable messages and datagrams (read by <see cref="IsOpen"/> from any thread).
    /// </summary>
    int _heldReceived;

    /// <inheritdoc/>
    public bool TryReceive(out PooledMessage message)
    {
        while (_inner.TryReceive(out var arrived)) Delay(arrived);

        long now = Stopwatch.GetTimestamp();
        bool reliable = _received.TryPeek(out var head) && head.Due <= now;
        if (_datagrams.TryPeek(out _, out long due) && due <= now && (!reliable || due < head.Due)) message = _datagrams.Dequeue();
        else if (reliable) message = _received.Dequeue().Message;
        else
        {
            message = default;
            return false;
        }

        Volatile.Write(ref _heldReceived, _received.Count + _datagrams.Count);
        return true;
    }

    /// <summary>
    /// Holds each packet until its own delivery time, preserving order only within the reliable stream.
    /// </summary>
    void Delay(PooledMessage arrived)
    {
        double delay = _conditions.DelayMs(_receiveRandom, !arrived.Datagram);
        if (delay < 0)
        {
            arrived.Dispose();
            return;
        }

        if (arrived.Datagram) _datagrams.Enqueue(arrived, Stopwatch.GetTimestamp() + (long)(delay * Stopwatch.Frequency / 1000));
        else _received.Enqueue((ReleaseAt(delay, ref _lastReceiveDue), arrived));

        Volatile.Write(ref _heldReceived, _received.Count + _datagrams.Count);
    }

    #endregion
}
