using System.Net;
using System.Net.Sockets;
using Meitou.Data.Parity;
using Meitou.Join;
using Meitou.Online;
using Meitou.Simulation.Replication;
using Meitou.Simulation.Replication.Protocol;
using Meitou.Simulation.Replication.Transport;

namespace Meitou.Launcher;

/// <summary>
/// A server's advertised mod list: <see cref="Names"/> in load order (empty for vanilla) and the full <see cref="Manifest"/> when the server
/// runs mods (null for vanilla, where no parity manifest is needed).
/// </summary>
/// <param name="Names">Mod names in the server's load order.</param>
/// <param name="Manifest">The validated parity manifest for a modded server, or null for vanilla.</param>
sealed record ServerModList(string[] Names, ModParityManifest? Manifest);

/// <summary>
/// Reads a server's mod order and parity manifest by the question any build may ask (<see cref="ClientMessage.ModList"/>): the launcher is
/// released apart from the game, so its own protocol version is seldom the servers'.
/// </summary>
sealed class ServerMods(ScannedServer server)
{
    /// <summary>
    /// Share a pending or successful lookup between the popup and Join for the life of this row.
    /// </summary>
    Task<ServerModList?>? _lookup;

    /// <summary>
    /// Retry after an unavailable response.
    /// </summary>
    public Task<ServerModList?> ReadAsync()
    {
        if (_lookup is null || _lookup is { IsCompletedSuccessfully: true, Result: null }) _lookup = FetchAsync();

        return _lookup;
    }

    /// <summary>
    /// Queries a direct UDP endpoint (<paramref name="target"/>) for its live server info, or null when unreachable.
    /// </summary>
    public static async Task<ScannedServer?> QueryAsync(JoinTarget target)
    {
        if (target.IsLobby) return null;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var hosts = await Dns.GetHostAddressesAsync(target.Host, timeout.Token);
            var host = hosts.FirstOrDefault(ip => ip.AddressFamily == AddressFamily.InterNetwork) ?? hosts.FirstOrDefault();
            if (host is null) return null;

            var answer = await ServerPing.AskAsync(new IPEndPoint(host, target.Port), TimeSpan.FromSeconds(1.5), 2, timeout.Token);
            if (answer is null) return null;

            var entry = new ServerEntry(target.Host, target.Port, answer.Info);
            return new ScannedServer(entry, answer.Info, answer.PingMs);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// An empty list for vanilla, null if the server failed to supply the advertised list.
    /// </summary>
    async Task<ServerModList?> FetchAsync()
    {
        if (server.Info.ModCount == 0) return new([], null);
        if (server.Info.Protocol < HubProtocol.ModListVersion) return null;

        var address = new TransportAddress(TransportKind.Udp, server.Entry.JoinHost, server.Entry.Port);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(6));

        try
        {
            using var connection = await Transports.ConnectAsync(address, timeout.Token).ConfigureAwait(false);
            if (!connection.TrySend([(byte)ClientMessage.ModList])) return null;

            while (true)
            {
                // Read before the last look: the server closes right after its answer.
                bool open = connection.IsOpen;
                if (connection.TryReceive(out var message))
                {
                    using (message)
                    {
                        return Decode(message.Memory, server.Info);
                    }
                }

                if (!open) return null;

                await Task.Delay(20, timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (Transports.IsConnectFailure(ex) || ex is OperationCanceledException or WireException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Accept only the manifest from the scan, with names validated by the game's decoder.
    /// </summary>
    static ServerModList? Decode(ReadOnlyMemory<byte> packet, ServerInfo info)
    {
        var reader = new WireReader();
        reader.Reset(packet);

        if (reader.ReadByte() != (byte)ServerMessage.ModManifest) return null;

        var bytes = HubProtocol.ReadModManifest(reader);
        if (!ModParityManifest.TryDecode(bytes, out var manifest, out _) || manifest is null) return null;
        if (manifest.Hash != info.ModsHash) return null;

        var names = manifest.ModFiles.Select(m => m.Name).ToArray();
        return names.Length == info.ModCount ? new(names, manifest) : null;
    }
}
