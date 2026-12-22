namespace ItemTrackerPlugin.Ingest;

/// <summary>
/// The zone a death happened in, by its asset name ("keeger_segment_mission_genrl_001_012"). Two lines
/// carry one, and a death writes either or both:
/// <list type="bullet">
/// <item><c>&lt;[ActorState] Dead&gt; ... ejected from zone '&lt;ship&gt;' [..] to zone '&lt;zone&gt;' [..]</c>, for a
/// player killed in a ship, some 30 seconds before the corpse is listed;</item>
/// <item><c>&lt;CEntity::OnOwnerRemoved - unblock removal&gt; Moving zone hosted child id = .. name =
/// CorpseMarker_.. into zone host id = .. name = &lt;zone&gt;</c>, some 12 seconds after it.</item>
/// </list>
/// It is the only thing that says where a death in open space was: on 2026-12-21 the location id was the
/// same (126935608) for deaths in the Glaciem Ring and in the Keeger Belt.
/// </summary>
public sealed record DeathZoneSeen(
    DateTimeOffset Timestamp,
    string Zone) : InventoryEvent(Timestamp);
