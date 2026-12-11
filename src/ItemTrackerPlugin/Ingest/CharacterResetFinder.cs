using System.Collections.Concurrent;

namespace ItemTrackerPlugin.Ingest;

/// <summary>
/// Finds the newest character reset in a log folder, whatever the wipe date says. The Settings tab
/// offers it as a wipe date ("Set to last patch reset"): a wipe date set too late hides every log, the
/// reset included, and the tracker only ever moves the date forward on its own, so it could not find
/// the way back by itself.
/// <para>
/// A reset is the rule <see cref="LogIngestor"/> uses: the character creator opening before the
/// session's first spawn (see <see cref="CharacterCreatorOpened"/>). Each file is read only up to
/// that first spawn, which comes early in an ordinary session, and a rotated backup's answer is
/// kept, since it never changes again; only the live Game.log is read on every call.
/// </para>
/// </summary>
internal sealed class CharacterResetFinder
{
    private readonly ConcurrentDictionary<string, (long Length, DateTime LastWrite, DateTimeOffset? Reset)> _backups =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// When the character creator last opened before a spawn in <paramref name="logDir"/>'s logs,
    /// or null when no log shows a reset. A file that cannot be read is left out.
    /// </summary>
    public DateTimeOffset? Latest(string logDir, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(logDir) || !Directory.Exists(logDir)) return null;

        DateTimeOffset? latest = null;
        foreach (var file in LogFileLocator.Discover(logDir, InventoryEventParser.Cutoff))
        {
            ct.ThrowIfCancellationRequested();
            DateTimeOffset? reset;
            try
            {
                reset = file.IsLive ? ResetIn(file.Path, ct) : BackupReset(file, ct);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked or gone since it was listed: the other files still answer, and the next
                // call reads this one again, since nothing was kept for it.
                continue;
            }

            if (reset is { } at && (latest is null || at > latest)) latest = at;
        }

        return latest;
    }

    private DateTimeOffset? BackupReset(LogFile file, CancellationToken ct)
    {
        var length = new FileInfo(file.Path).Length;
        if (_backups.TryGetValue(file.Path, out var kept) && kept.Length == length && kept.LastWrite == file.LastWrite)
            return kept.Reset;

        var reset = ResetIn(file.Path, ct);
        _backups[file.Path] = (length, file.LastWrite, reset);
        return reset;
    }

    /// <summary>
    /// The character creator's opening before the first spawn in one file, or null. Reading stops at
    /// the first spawn: after it, the creator is not a reset.
    /// </summary>
    internal static DateTimeOffset? ResetIn(string path, CancellationToken ct = default)
    {
        DateTimeOffset? reset = null;
        foreach (var line in new ByteLineReader().ReadLines(path))
        {
            ct.ThrowIfCancellationRequested();
            if (!LogLine.TryParse(line.Text, out var log) || log.Timestamp < InventoryEventParser.Cutoff) continue;

            switch (InventoryEventParser.Parse(log))
            {
                case CharacterCreatorOpened opened:
                    reset ??= opened.Timestamp;
                    break;

                // The same spawn LogIngestor takes as the session's first location.
                case LocationChanged change when change.NewLocationId != "0" || change.NewLandingId != "0":
                    return reset;
            }
        }

        return reset;
    }
}
