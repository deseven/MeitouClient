using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Replication.Protocol;

namespace Meitou.Game.Host.Replica;

/// <summary>
/// Bridges brief gaps after interpolation reaches the newest reliable frame. Only the drawn character and its camera receive the offset.
/// </summary>
internal sealed class PlayerMotion
{
    /// <summary>
    /// Continue a measured direction for at most 150 ms. Fresh absolute samples can cover up to half a second of missing frames.
    /// </summary>
    const float CoastSeconds = 0.15f, SampleSeconds = 0.5f;

    /// <summary>
    /// Maximum displacement from the last reliable position, in world units.
    /// </summary>
    const float MaxLead = 35;

    /// <summary>
    /// A walk seen in consecutive reliable snapshots. Offsets are relative to the ordinary interpolated position.
    /// </summary>
    sealed class Track
    {
        /// <summary>
        /// The last two reliable positions and their difference.
        /// </summary>
        public Vector3 From, To, Step;

        /// <summary>
        /// Most recent datagram position, visual correction and last interpolated position.
        /// </summary>
        public Vector3 Sample, Offset, Last;

        /// <summary>
        /// Reliable tick last seen and optional later sample tick.
        /// </summary>
        public long Tick, SampleTick;
    }

    /// <summary>
    /// Current free walkers, keyed by slot and generation.
    /// </summary>
    readonly Dictionary<CharacterId, Track> _tracks = [];

    /// <summary>
    /// World and tick of the shown frame, and the distance in ticks between its endpoints.
    /// </summary>
    long _epoch, _tick, _ticks;

    /// <summary>
    /// The current seat's faction. A transfer invalidates samples of the old view.
    /// </summary>
    int _faction;

    /// <summary>
    /// Real seconds at the end of the reliable interpolation buffer.
    /// </summary>
    float _dry;

    /// <summary>
    /// Latest disposable sample already distributed across the tracks.
    /// </summary>
    long _sampleTick;

    /// <summary>
    /// Number of displayed frames with a visual lead during a gap.
    /// </summary>
    internal long Extended { get; private set; }

    /// <summary>
    /// Extended frames with movement supplied by a newer datagram.
    /// </summary>
    internal long Assisted { get; private set; }

    /// <summary>
    /// Starts fresh on discontinuities and discards characters missing from the new view.
    /// </summary>
    internal void Take(ReplicaFrame frame)
    {
        var current = frame.Current;
        bool discontinuity = frame.Previous.Tick != _tick || frame.Tick <= _tick;
        if (_epoch != frame.Epoch || _faction != current.Viewer.Faction || discontinuity || current.Clock.IsPaused)
        {
            _tracks.Clear();
            _sampleTick = 0;
        }

        _dry = 0;
        _ticks = frame.Tick - frame.Previous.Tick;
        (_epoch, _tick, _faction) = (frame.Epoch, frame.Tick, current.Viewer.Faction);
        if (current.Clock.IsPaused) return;

        foreach (var c in current.Characters)
        {
            if (!c.IsPlayer || !WalkPrediction.CanWalk(c) || c.InCombat || c.Ragdoll is not null || c.DrawnPose is not null || !c.Carrying.IsNone)
                continue;

            if (!_tracks.TryGetValue(c.Id, out var track) || Jumped(c.Position - track.To))
            {
                track = new Track { To = c.Position, Last = c.Position };
                _tracks[c.Id] = track;
            }

            track.Tick = _tick;
            track.From = track.To;
            track.To = c.Position;
            track.Step = track.To - track.From;
        }

        foreach (var (id, track) in _tracks)
            if (track.Tick != _tick) _tracks.Remove(id);
    }

    /// <summary>
    /// Use the walk prediction teleport threshold for reliable positions and datagrams alike.
    /// </summary>
    static bool Jumped(Vector3 delta) => delta.LengthSquared() > WalkPrediction.MaxJump * WalkPrediction.MaxJump;

    /// <summary>
    /// Use the same offset for drawing, picking and camera tracking.
    /// </summary>
    internal Vector3 Offset(CharacterId id) => _tracks.TryGetValue(id, out var track) ? track.Offset : Vector3.Zero;

    /// <summary>
    /// Ordinary interpolation is untouched until the buffer runs out. A predicted walk start already owns its own lead.
    /// </summary>
    internal void Advance(ReplicaFrame frame, float alpha, bool newest, double seconds, double tickSeconds, MotionPacket? packet, WalkPrediction walk)
    {
        if (_tracks.Count == 0 || _ticks <= 0 || seconds <= 0) return;

        float dt = (float)seconds;
        _dry = newest && alpha >= 1 ? _dry + dt : 0;
        if (_dry > 0 && packet is not null) Receive(frame, packet);

        bool extended = false, assisted = false;
        foreach (var (id, track) in _tracks)
        {
            var position = Vector3.Lerp(track.From, track.To, alpha);
            if (walk.OffsetOf(id) != Vector3.Zero) track.Offset = Vector3.Zero;
            else if (_dry > 0 && track.Step.LengthSquared() > 0.01f)
            {
                var before = track.Offset;
                if (_dry - dt < SampleSeconds) Extend(track, dt, (float)tickSeconds);

                extended |= before != track.Offset;
                assisted |= track.SampleTick > _tick && before != track.Offset;
            }
            else if (track.Offset != Vector3.Zero)
            {
                float decay = MathF.Exp(-dt / CoastSeconds);
                track.Offset = WalkPrediction.Settle(track.Offset, position - track.Last, track.Step != Vector3.Zero, decay, 0.5f);
                if (track.Offset.LengthSquared() < 0.0001f) track.Offset = Vector3.Zero;
            }

            track.Last = position;
        }

        if (extended) Extended++;
        if (assisted) Assisted++;
    }

    /// <summary>
    /// Only known IDs in the same reliable world and faction can contribute a position.
    /// </summary>
    void Receive(ReplicaFrame frame, MotionPacket packet)
    {
        if (packet.Epoch != frame.Timing.Epoch || packet.Faction != _faction || packet.Tick <= Math.Max(_tick, _sampleTick)) return;

        _sampleTick = packet.Tick;
        foreach (var point in packet.Points)
        {
            if (!_tracks.TryGetValue(point.Id, out var track)) continue;

            track.Sample = point.Position;
            track.SampleTick = packet.Tick;
        }
    }

    /// <summary>
    /// Interpolate towards a later absolute sample when available. Bound both the distance from authority and corrections on packet arrival.
    /// </summary>
    void Extend(Track track, float dt, float tickSeconds)
    {
        var velocity = track.Step / (_ticks * tickSeconds);
        var target = velocity * Math.Min(_dry, CoastSeconds);
        if (track.SampleTick > _tick)
        {
            float span = (track.SampleTick - _tick) * tickSeconds;
            var delta = track.Sample - track.To;
            if (Jumped(delta)) return;

            target = delta * Math.Min(1, Math.Min(_dry, SampleSeconds) / span);
        }

        float distance = target.Length();
        if (distance > MaxLead) target *= MaxLead / distance;

        // A second gap can start while the first correction is settling. Do not rewind a continuing walk as its gap timer restarts.
        var change = target - track.Offset;
        if (Vector3.Dot(change, track.Step) < 0 && Vector3.Dot(target, track.Step) >= 0) return;

        float limit = dt * velocity.Length() * 1.25f;
        float length = change.Length();
        track.Offset = length > limit ? track.Offset + change * (limit / length) : target;
    }
}
