using System.Diagnostics;
using System.Globalization;
using Meitou.Content;
using Meitou.Data.Parity;
using Meitou.Steam;

namespace Meitou.Launcher;

/// <summary>
/// How the launcher resolves the game version a server runs before launching.
/// </summary>
enum ServerVersionKind
{
    /// <summary>
    /// The server runs the version Play already starts (or the server's version is unknown).
    /// </summary>
    Matched,

    /// <summary>
    /// The server's version is already installed locally and will be launched for this join.
    /// </summary>
    UseInstalled,

    /// <summary>
    /// The server's version is listed on GitHub with a build for this platform and can be downloaded.
    /// </summary>
    InstallRelease,

    /// <summary>
    /// The server's version is neither installed nor downloadable for this platform.
    /// </summary>
    Unavailable,
}

/// <summary>
/// The version step of joining a server.
/// </summary>
/// <param name="Kind">What needs to happen for the game version.</param>
/// <param name="Version">The resolved version tag without a leading <c>v</c>, when known.</param>
/// <param name="Release">The GitHub release to install when <see cref="Kind"/> is <see cref="ServerVersionKind.InstallRelease"/>.</param>
/// <param name="Reason">Why the version cannot be obtained when <see cref="Kind"/> is <see cref="ServerVersionKind.Unavailable"/>.</param>
sealed record ServerVersionPlan(ServerVersionKind Kind, string? Version, Release? Release, string? Reason);

/// <summary>
/// Everything the launcher checks and prepares before launching the game onto a server: game version, local and cached mods, Workshop downloads,
/// C# code mod warnings and session load order.
/// </summary>
/// <param name="Version">How the server's game version will be satisfied.</param>
/// <param name="ServerMods">The server's advertised mod list and manifest, or null when unavailable.</param>
/// <param name="SelectedCache">Verified <c>mp-mod-cache</c> entries (mod name to digest) to mount for this session.</param>
/// <param name="WorkshopDataDownloads">Missing or outdated data-only Workshop mods to fetch into <c>mp-mod-cache</c>.</param>
/// <param name="WorkshopSubDownloads">Missing or outdated script or code Workshop mods that require Steam subscription.</param>
/// <param name="DisabledCodeMods">Already-installed matching C# code mods that are disabled in the player's regular list.</param>
/// <param name="UnresolvedMods">Mods that cannot be fetched from Steam Workshop in the launcher.</param>
/// <param name="SteamMissing">Whether Workshop downloads were needed but no Steam API library was found.</param>
/// <param name="PlaylistDiffers">Whether the server's load order differs from the player's currently enabled mods.</param>
sealed record ServerJoinPlan(
    ServerVersionPlan Version,
    ServerModList? ServerMods,
    Dictionary<string, string> SelectedCache,
    List<ModParityEntry> WorkshopDataDownloads,
    List<ModParityEntry> WorkshopSubDownloads,
    List<string> DisabledCodeMods,
    List<string> UnresolvedMods,
    bool SteamMissing,
    bool PlaylistDiffers)
{
    /// <summary>
    /// Whether a game release must be downloaded before launching.
    /// </summary>
    public bool NeedsVersionInstall => Version.Kind == ServerVersionKind.InstallRelease;

    /// <summary>
    /// Whether any Workshop mod fetch or subscription must run before launching.
    /// </summary>
    public bool NeedsModSync => WorkshopDataDownloads.Count > 0 || WorkshopSubDownloads.Count > 0;

    /// <summary>
    /// Whether the launcher should ask the player for confirmation before preparing and joining.
    /// </summary>
    public bool NeedsPrompt => Version.Kind != ServerVersionKind.Matched || NeedsModSync || DisabledCodeMods.Count > 0
        || UnresolvedMods.Count > 0 || PlaylistDiffers;

    /// <summary>
    /// All C# code mods that would be newly enabled or downloaded for this join.
    /// </summary>
    public List<string> AllCodeMods =>
        [.. DisabledCodeMods.Concat(WorkshopSubDownloads.Where(m => m.HasCode).Select(m => m.Name)).Distinct(StringComparer.OrdinalIgnoreCase)];
}

/// <summary>
/// Result of running the Workshop mod sync stage before joining a server.
/// </summary>
/// <param name="FailedMods">Mods whose Workshop fetch or subscription did not yield a copy matching the server.</param>
/// <param name="Problem">A fatal error (such as full cache or unreachable Steam) that stopped the sync, or null.</param>
sealed record ServerModSyncOutcome(IReadOnlyList<string> FailedMods, string? Problem);

/// <summary>
/// Plans and runs pre-launch server preparation: resolves the server's game version, compares its <see cref="ModParityManifest"/> against local
/// installs and <c>mp-mod-cache</c>, fetches Workshop data mods into the cache, subscribes to Workshop script/code mods, and writes the session
/// mod list without modifying the player's regular <c>mods.cfg</c>.
/// </summary>
static class ServerJoinPrep
{
    /// <summary>
    /// Maximum number of mod names listed inline before summarising with "and N more".
    /// </summary>
    const int MaxListedMods = 6;

    /// <summary>
    /// Translates <paramref name="text"/> in the launcher's language with placeholders filled.
    /// </summary>
    static string Tr(string text, params object?[] args) => LauncherText.Translate(text, args);

    #region Planning

    /// <summary>
    /// Decides whether the server's version matches <paramref name="playVersion"/>, is already installed, can be downloaded from GitHub, or is
    /// unavailable.
    /// </summary>
    public static ServerVersionPlan PlanVersion(string? serverVersion, string? playVersion, IReadOnlyList<string> installedVersions,
        IReadOnlyList<Release> allReleases)
    {
        if (string.IsNullOrWhiteSpace(serverVersion)) return new(ServerVersionKind.Matched, playVersion, null, null);

        string wanted = serverVersion.TrimStart('v');
        if (playVersion is not null && string.Equals(wanted, playVersion.TrimStart('v'), StringComparison.OrdinalIgnoreCase))
            return new(ServerVersionKind.Matched, playVersion, null, null);

        string? installed = installedVersions.FirstOrDefault(
            v => string.Equals(v.TrimStart('v'), wanted, StringComparison.OrdinalIgnoreCase));
        if (installed is not null) return new(ServerVersionKind.UseInstalled, installed, null, null);

        var release = allReleases.FirstOrDefault(
            r => r.Kind == ReleaseKind.Game && string.Equals(r.Version.TrimStart('v'), wanted, StringComparison.OrdinalIgnoreCase));
        if (release is null)
            return new(ServerVersionKind.Unavailable, wanted, null,
                Tr("This server runs Meitou v{1}, which is not installed and not available to download.", wanted));

        if (release.Asset is null)
            return new(ServerVersionKind.Unavailable, wanted, null,
                Tr("This server runs Meitou v{1}, which has no build for {2}.", wanted, Releases.Channel));

        return new(ServerVersionKind.InstallRelease, release.Version, release, null);
    }

    /// <summary>
    /// Inspects installed mods and <c>mp-mod-cache</c> off the UI thread to build the complete preparation plan for joining a server.
    /// </summary>
    public static async Task<ServerJoinPlan> PlanAsync(GameInstall install, IReadOnlyList<ModRow> currentMods, ServerVersionPlan versionPlan,
        ServerModList? serverMods, CancellationToken ct)
    {
        string[] enabledNames = currentMods.Where(m => m.Enabled).Select(m => m.Name).ToArray();
        if (serverMods is null)
            return new(versionPlan, null, [], [], [], [], [], false, false);

        bool playlistDiffers = !enabledNames.SequenceEqual(serverMods.Names, StringComparer.OrdinalIgnoreCase);
        if (serverMods.Manifest is not { } manifest)
            return new(versionPlan, serverMods, [], [], [], [], [], false, playlistDiffers);

        var enabledSet = new HashSet<string>(enabledNames, StringComparer.OrdinalIgnoreCase);
        return await Task.Run(() => InspectManifest(install, manifest, versionPlan, serverMods, enabledSet, playlistDiffers, ct), ct);
    }

    /// <summary>
    /// Compares every entry in <paramref name="manifest"/> against local mods and <c>mp-mod-cache</c>.
    /// </summary>
    static ServerJoinPlan InspectManifest(GameInstall install, ModParityManifest manifest, ServerVersionPlan versionPlan,
        ServerModList serverMods, HashSet<string> enabledSet, bool playlistDiffers, CancellationToken ct)
    {
        var localMods = ModList.Discover(install).ToDictionary(m => m.Name, StringComparer.Ordinal);
        string? steamLibrary = LocateSteamLibrary(install);

        Dictionary<string, string> selectedCache = [];
        List<ModParityEntry> dataDownloads = [];
        List<ModParityEntry> subDownloads = [];
        List<string> disabledCode = [];
        List<string> unresolved = [];
        bool steamMissing = false;

        foreach (var entry in manifest.ModFiles)
        {
            ct.ThrowIfCancellationRequested();

            if (localMods.TryGetValue(entry.Name, out var local) && entry.SameContent(ModParityBuilder.EntryOf(local)))
            {
                if (entry.HasCode && !enabledSet.Contains(entry.Name)) disabledCode.Add(entry.Name);
                continue;
            }

            if (FindCached(entry, ct) is { } digest)
            {
                selectedCache[entry.Name] = digest;
                continue;
            }

            if (entry.WorkshopId == 0)
            {
                unresolved.Add(entry.Name);
                continue;
            }

            if (steamLibrary is null)
            {
                steamMissing = true;
                unresolved.Add(entry.Name);
                continue;
            }

            if (ModPackage.Eligible(entry)) dataDownloads.Add(entry);
            else subDownloads.Add(entry);
        }

        return new(versionPlan, serverMods, selectedCache, dataDownloads, subDownloads, disabledCode, unresolved, steamMissing, playlistDiffers);
    }

    /// <summary>
    /// Looks up a verified cached copy of <paramref name="entry"/>, ignoring cache I/O errors so a download can replace it.
    /// </summary>
    static string? FindCached(ModParityEntry entry, CancellationToken ct)
    {
        try
        {
            return ModCache.Find(entry, offered: null, ct);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Builds human-readable summary lines describing every action <paramref name="plan"/> will take before joining.
    /// </summary>
    public static List<string> BuildSummaryLines(ServerJoinPlan plan)
    {
        List<string> lines = [];

        if (plan.Version.Kind == ServerVersionKind.UseInstalled && plan.Version.Version is { } installed)
            lines.Add(Tr("Use installed Meitou {1} for this join (your default version stays unchanged).", Releases.Display(installed)));
        else if (plan.Version.Kind == ServerVersionKind.InstallRelease && plan.Version.Release is { } release)
            lines.Add(FormatVersionInstall(release));

        if (plan.WorkshopDataDownloads.Count > 0)
            lines.Add(Tr("Download {1} mod(s) from Steam Workshop (temporary cache): {2}",
                plan.WorkshopDataDownloads.Count, FormatModNames(plan.WorkshopDataDownloads.Select(m => m.Name))));

        if (plan.WorkshopSubDownloads.Count > 0)
            lines.Add(Tr("Subscribe to {1} mod(s) on Steam Workshop: {2}",
                plan.WorkshopSubDownloads.Count, FormatModNames(plan.WorkshopSubDownloads.Select(m => m.Name))));

        if (plan.AllCodeMods is { Count: > 0 } codeMods)
            lines.Add(Tr("C# code mod(s) will run on your computer: {1}", FormatModNames(codeMods)));

        if (plan.PlaylistDiffers && plan.ServerMods is { } mods)
            lines.Add(mods.Names.Length == 0
                ? Tr("Use vanilla (no mods) for this session (your own mod list stays unchanged).")
                : Tr("Use the server's mod list ({1} mods) for this session (your own mod list stays unchanged).", mods.Names.Length));

        if (plan.UnresolvedMods.Count > 0)
            lines.Add(plan.SteamMissing
                ? Tr("Steam is unavailable, so Workshop mods could not be fetched before launching: {1}", FormatModNames(plan.UnresolvedMods))
                : Tr("Not available from Steam Workshop (the game will check with the server): {1}", FormatModNames(plan.UnresolvedMods)));

        return lines;
    }

    /// <summary>
    /// Formats the version download line with the asset size in MB when known.
    /// </summary>
    static string FormatVersionInstall(Release release)
    {
        string display = Releases.Display(release.Version);
        if (release.Asset is not { Size: > 0 } asset) return Tr("Download and install Meitou {1}.", display);

        string mb = (asset.Size / 1e6).ToString("0.0", CultureInfo.InvariantCulture);
        return Tr("Download and install Meitou {1} ({2} MB).", display, mb);
    }

    /// <summary>
    /// Joins the first few mod names and appends "and N more" when the list is longer.
    /// </summary>
    public static string FormatModNames(IEnumerable<string> names)
    {
        var list = names.ToList();
        if (list.Count <= MaxListedMods) return string.Join(", ", list);

        return string.Join(", ", list.Take(MaxListedMods).Append(Tr("and {1} more", list.Count - MaxListedMods)));
    }

    #endregion

    #region Sync and session files

    /// <summary>
    /// Downloads missing Workshop data mods into <c>mp-mod-cache</c> and subscribes to Workshop script/code mods, reporting progress through
    /// <paramref name="report"/>.
    /// </summary>
    public static async Task<ServerModSyncOutcome> SyncModsAsync(GameInstall install, ServerJoinPlan plan,
        Action<string, string, double> report, CancellationToken ct)
    {
        if (!plan.NeedsModSync) return new([], null);

        string? library = LocateSteamLibrary(install);
        if (library is null) return new([], Tr("Steam's library was not found."));

        int total = plan.WorkshopDataDownloads.Count + plan.WorkshopSubDownloads.Count;
        int step = 0;
        List<string> failed = [];

        try
        {
            foreach (var entry in plan.WorkshopDataDownloads)
            {
                ct.ThrowIfCancellationRequested();
                bool ok = await FetchDataModAsync(library, entry, plan.SelectedCache, report, step, total, ct);
                if (!ok) failed.Add(entry.Name);
                step++;
            }

            foreach (var entry in plan.WorkshopSubDownloads)
            {
                ct.ThrowIfCancellationRequested();
                string? problem = await SubscribeModAsync(library, entry, report, step, total, ct);
                if (problem is not null) return new(failed, problem);
                if (!ModSyncVerifier.InstalledAsServer(install, plan.ServerMods!.Manifest!)(entry.Name)) failed.Add(entry.Name);
                step++;
            }

            return new(failed, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new(failed, e.Message);
        }
    }

    /// <summary>
    /// Fetches a single data-only Workshop item without subscribing, verifies its parity digests and installs it into <c>mp-mod-cache</c>.
    /// </summary>
    static async Task<bool> FetchDataModAsync(string library, ModParityEntry entry, Dictionary<string, string> selectedCache,
        Action<string, string, double> report, int index, int total, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        string status = Tr("Steam workshop ({1}/{2}): Downloading {3}", index + 1, total, entry.Name);

        void ReportBytes(long done, long bytesTotal)
        {
            double itemFraction = bytesTotal > 0 ? Math.Clamp((double)done / bytesTotal, 0, 1) : 0;
            double speed = done / Math.Max(0.1, clock.Elapsed.TotalSeconds);
            string detail = bytesTotal > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0:N1} / {1:N1} MiB · {2:N1} MiB/s",
                    done / 1048576d, bytesTotal / 1048576d, speed / 1048576d)
                : "";
            report(status, detail, (index + itemFraction) / total);
        }

        ReportBytes(0, 0);
        string? folder = await WorkshopFetch.Fetch(library, entry.WorkshopId, ReportBytes, ct);
        ct.ThrowIfCancellationRequested();
        if (folder is null) return false;

        var mod = new ModInfo(entry.Name, Path.Combine(folder, entry.Name + ".mod"), ModSource.Workshop);
        if (!File.Exists(mod.Path) || !entry.SameContent(ModParityBuilder.EntryOf(mod))) return false;

        long used = ModCache.Used();
        using var file = ModCache.Temporary();
        ModPackage package;
        try
        {
            package = ModPackage.Pack(mod, file, ct);
        }
        catch (InvalidDataException)
        {
            return false;
        }

        if (used + package.Size > ModCache.Capacity) throw new IOException(Tr("Mod cache full. Clear it in Settings."));

        selectedCache[entry.Name] = ModCache.Install(entry, package, file, workshop: true, ct);
        return true;
    }

    /// <summary>
    /// Subscribes to a script or code Workshop item through Steam and waits for installation.
    /// </summary>
    static async Task<string?> SubscribeModAsync(string library, ModParityEntry entry,
        Action<string, string, double> report, int index, int total, CancellationToken ct)
    {
        report(Tr("Steam workshop ({1}/{2}): Downloading {3}", index + 1, total, entry.Name), "", (double)index / total);
        var result = await WorkshopSubscribeProcess.RunAsync(library, [entry.WorkshopId], ct);
        ct.ThrowIfCancellationRequested();
        if (result.Problem is not null) return result.Problem;
        if (result.Items.FirstOrDefault(i => i.Problem is not null) is { } refused) return $"{refused.Id}: {refused.Problem}";
        if (result.Items.Any(i => !i.Installed)) return Tr("Steam is still downloading the items. Try again in a moment.");

        return null;
    }

    /// <summary>
    /// Writes <c>mp-session/mods.cfg</c> and <c>mp-session/packages.json</c> for the server join without modifying the player's own mod list.
    /// </summary>
    public static bool TryWriteSessionMods(string[]? names, IReadOnlyDictionary<string, string> selectedCache, out string? path, out string? error)
    {
        path = null;
        error = null;
        if (names is null) return true;

        try
        {
            ModSession.RememberPlayerList(null);
            path = ModSession.ModsCfgPath;
            ModList.WriteModsCfg(path, names);
            ModCache.Select(selectedCache);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = Tr("Could not save the mod list: {1}", ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Locates the Steam API library usable on this platform (Windows install DLL, macOS client dylib, or Linux SDK library).
    /// </summary>
    static string? LocateSteamLibrary(GameInstall install) =>
        SteamLibrary.Locate(install) ?? (OperatingSystem.IsLinux() ? SteamLibrary.LocateLinux(out _) : null);

    #endregion
}
