using System.Text.Json;
using Meitou.Content;

namespace Meitou.Data.Parity;

/// <summary>
/// Verified multiplayer data, addressed by the complete package digest. Only the current session's map participates in mod discovery.
/// </summary>
public static class ModCache
{
    /// <summary>
    /// Limit on all cached downloads combined.
    /// </summary>
    public const long Capacity = 16L << 30;

    /// <summary>
    /// Independent of both the install and the Workshop.
    /// </summary>
    public static string Root => MultiplayerCache.Root;

    /// <summary>
    /// The selection travels beside the session list, outside the cache.
    /// </summary>
    static string Selection => DataFolder.Folder(ModSession.Folder, "packages.json");

    /// <summary>
    /// The mounted assets and their full hashes for the hello.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Active => ModList.SessionMods.ToDictionary(m => m.Name, m => Path.GetFileName(m.Folder));

    /// <summary>
    /// A temporary file outside any discoverable mod folder, removed on every exit path.
    /// </summary>
    public static FileStream Temporary()
    {
        Directory.CreateDirectory(Root);
        return new FileStream(Path.Combine(Root, Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 128 * 1024, FileOptions.DeleteOnClose);
    }

    /// <summary>
    /// Looks up a previously verified Workshop download when the server does not publish an asset digest.
    /// </summary>
    static string WorkshopIndex(ModParityEntry entry) => Path.Combine(Root, $"steam-{entry.WorkshopId}-{entry.DataDigest}");

    /// <summary>
    /// Rechecks the bytes on disk, including all assets, before accepting a cache hit.
    /// </summary>
    public static string? Find(ModParityEntry entry, ModPackage? offered, CancellationToken cancel)
    {
        if (!ModPackage.Eligible(entry) || !ModPackage.ValidDigest(entry.DataDigest)) return null;

        string? digest = offered?.Digest;
        if (digest is null && entry.WorkshopId != 0 && File.Exists(WorkshopIndex(entry))) digest = File.ReadAllText(WorkshopIndex(entry));
        if (digest is null || !ModPackage.ValidDigest(digest)) return null;

        var mod = Cached(entry.Name, digest);
        if (!File.Exists(mod.Path)) return null;

        try
        {
            if (ModPackage.Pack(mod, cancel: cancel).Digest == digest && entry.SameContent(ModParityBuilder.EntryOf(mod))) return digest;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"mods      cache: {e.Message}");
        }

        return null;
    }

    /// <summary>
    /// The root file of a single cached data mod.
    /// </summary>
    static ModInfo Cached(string name, string digest) => new(name, Path.Combine(Root, digest, name + ".mod"), ModSource.Local);

    /// <summary>
    /// A staged copy becomes visible only after canonical asset and simulation hashes both match.
    /// </summary>
    public static string Install(ModParityEntry entry, ModPackage package, Stream input, bool workshop, CancellationToken cancel)
    {
        if (!ModPackage.Eligible(entry) || !ModPackage.ValidDigest(package.Digest) || !ModPackage.ValidDigest(entry.DataDigest))
            throw new InvalidDataException("Invalid package.");

        string staging = Path.Combine(Root, Path.GetRandomFileName());
        Directory.CreateDirectory(staging);
        try
        {
            package.Extract(input, entry.Name, staging, cancel);
            var mod = new ModInfo(entry.Name, Path.Combine(staging, entry.Name + ".mod"), ModSource.Local);
            if (ModPackage.Pack(mod, cancel: cancel) != package || !entry.SameContent(ModParityBuilder.EntryOf(mod)))
                throw new InvalidDataException("Downloaded files do not match.");

            cancel.ThrowIfCancellationRequested();
            string target = Path.Combine(Root, package.Digest);
            if (Directory.Exists(target))
            {
                if (Active.Values.Contains(package.Digest)) throw new IOException("Cache entry in use.");

                Directory.Delete(target, recursive: true);
            }

            Directory.Move(staging, target);
            if (workshop) File.WriteAllText(WorkshopIndex(entry), package.Digest);

            return package.Digest;
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    /// <summary>
    /// The bytes already committed to the cache. No link traversal.
    /// </summary>
    public static long Used() => Directory.Exists(Root)
        ? ModFolderDigests.FilesOf(Root).Sum(f => new FileInfo(f.Full).Length)
        : 0;

    /// <summary>
    /// Records only the verified names and addresses, never paths provided by the server. Uses <see cref="Utf8JsonWriter"/> so Native AOT callers
    /// (the launcher) need no reflection JSON serializer.
    /// </summary>
    public static void Select(IReadOnlyDictionary<string, string> selected)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Selection)!);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (name, digest) in selected) writer.WriteString(name, digest);
            writer.WriteEndObject();
        }

        File.WriteAllBytes(Selection, stream.ToArray());
    }

    /// <summary>
    /// Resolves the session's selection before the first load. A missing or modified entry aborts the join.
    /// </summary>
    public static void Mount()
    {
        if (!File.Exists(Selection)) return;

        using var doc = JsonDocument.Parse(File.ReadAllBytes(Selection));
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid session mod.");

        List<ModInfo> mods = [];
        foreach (var entry in doc.RootElement.EnumerateObject())
        {
            string name = entry.Name;
            string? digest = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null;
            if (!ModParityCodec.IsSafeName(name) || digest is null || !ModPackage.ValidDigest(digest))
                throw new InvalidDataException("Invalid session mod.");

            var mod = Cached(name, digest);
            if (ModPackage.Pack(mod).Digest != digest) throw new InvalidDataException("Session mod changed.");

            mods.Add(mod);
        }

        ModList.MountSessionMods(mods);
    }
}
