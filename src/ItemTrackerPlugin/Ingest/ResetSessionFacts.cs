namespace ItemTrackerPlugin.Ingest;

/// <summary>What one log says about a character reset; see <see cref="CharacterResetFinder"/>.</summary>
/// <param name="Build">The game build, from the name or the header; null for a log the tracker skips.</param>
/// <param name="StartedAt">The first timestamped line, the order the resolver takes sessions in.</param>
/// <param name="ResetAt">When the character creator opened before the first spawn, or null.</param>
/// <param name="Spawned">Whether the session reached a location.</param>
internal readonly record struct ResetSessionFacts(int? Build, DateTimeOffset? StartedAt, DateTimeOffset? ResetAt, bool Spawned);
