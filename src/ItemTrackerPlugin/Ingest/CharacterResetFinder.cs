using System.Collections.Concurrent;

namespace ItemTrackerPlugin.Ingest;

/// <summary>
/// Finds the newest patch reset in a log folder, whatever the wipe date says. The Settings tab
/// offers it as a wipe date ("Set to last patch reset"): a wipe date set too late hides every log, the
/// reset included, and the tracker only ever moves the date forward on its own, so it could not find
/// the way back by itself.
/// <para>
/// A patch reset is the one the tracker acts on (<c>HoldingResolver.LoadUpdates</c>, which
/// <c>LogWatchService.FollowCharacterReset</c> follows): the character creator opening before the
/// session's first spawn (see <see cref="CharacterCreatorOpened"/>), in a build newer than every build
/// before it, before any session of that build spawned. A creator the player opens later in a build
/// has no update to hang off and is not one. Sessions are taken in the order they started, as the
/// resolver takes them.
/// </para>
/// <para>
/// Each file is read only up to its first spawn, which comes early in an ordinary session, and a
/// rotated backup's answer is kept, since it never changes again; only the live Game.log is read on
/// every call.
/// </para>
/// </summary>
internal sealed class CharacterResetFinder
{
    private readonly ConcurrentDictionary<string, (long Length, DateTime LastWrite, ResetSessionFacts Facts)> _backups =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When the newest patch reset in <paramref name="logDir"/>'s logs happened, or null when the logs
    /// show none. A file that cannot be read is left out.
    /// </summary>
    public DateTimeOffset? Latest(string logDir, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(logDir) || !Directory.Exists(logDir)) return null;

        var files = LogFileLocator.Discover(logDir, InventoryEventParser.Cutoff);
        var sessions = new List<ResetSessionFacts>(files.Count);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                sessions.Add(file.IsLive ? Read(file.Path, ct) : Backup(file, ct));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or gone since it was listed: the other files still answer, and the next
                // call reads this one again, since nothing was kept for it.
                continue;
            }
        }

        // Backups rotated away or deleted are never asked about again.
        foreach (var path in _backups.Keys)
        {
            if (!files.Any(f => !f.IsLive && string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase)))
                _backups.TryRemove(path, out _);
        }

        return LatestPatchReset(sessions);
    }

    /// <summary>The rule of <c>HoldingResolver.LoadUpdates</c>, over sessions read straight from the logs.</summary>
    internal static DateTimeOffset? LatestPatchReset(IEnumerable<ResetSessionFacts> sessions)
    {
        var firstPlayed = new List<int>();
        var spawned = new HashSet<int>();
        var resets = new Dictionary<int, DateTimeOffset>();
        foreach (var session in sessions.Where(s => s.Build is not null && s.StartedAt is not null).OrderBy(s => s.StartedAt))
        {
            var build = session.Build!.Value;
            if (!firstPlayed.Contains(build)) firstPlayed.Add(build);

            // Before this session's own spawn is counted: a reset session spawns only after the creator.
            if (session.ResetAt is { } at && !spawned.Contains(build)) resets.TryAdd(build, at);
            if (session.Spawned) spawned.Add(build);
        }

        DateTimeOffset? latest = null;
        int? newest = null;
        foreach (var build in firstPlayed)
        {
            if (newest is not null && build > newest && resets.TryGetValue(build, out var at) && (latest is null || at > latest))
                latest = at;
            if (newest is null || build > newest) newest = build;
        }

        return latest;
    }

    private ResetSessionFacts Backup(LogFile file, CancellationToken ct)
    {
        var length = new FileInfo(file.Path).Length;
        if (_backups.TryGetValue(file.Path, out var kept) && kept.Length == length && kept.LastWrite == file.LastWrite)
            return kept.Facts;

        var facts = Read(file.Path, ct);
        _backups[file.Path] = (length, file.LastWrite, facts);
        return facts;
    }

    /// <summary>
    /// What one file says, read up to its first spawn: after it, the creator is not a reset. Lines
    /// before <see cref="InventoryEventParser.Cutoff"/> are skipped as the ingestor skips them, but
    /// still date the session.
    /// </summary>
    internal static ResetSessionFacts Read(string path, CancellationToken ct = default)
    {
        var build = LogFileLocator.BuildOf(path);
        DateTimeOffset? startedAt = null, resetAt = null;
        foreach (var line in new ByteLineReader().ReadLines(path))
        {
            ct.ThrowIfCancellationRequested();
            if (!LogLine.TryParse(line.Text, out var log)) continue;
            startedAt ??= log.Timestamp;
            if (log.Timestamp < InventoryEventParser.Cutoff) continue;

            switch (InventoryEventParser.Parse(log))
            {
                case CharacterCreatorOpened opened:
                    resetAt ??= opened.Timestamp;
                    break;

                // The same spawn LogIngestor takes as the session's first location.
                case LocationChanged change when change.NewLocationId != "0" || change.NewLandingId != "0":
                    return new ResetSessionFacts(build, startedAt, resetAt, Spawned: true);
            }
        }

        return new ResetSessionFacts(build, startedAt, resetAt, Spawned: false);
    }
}
