using System.Text.Json.Nodes;
using ItemTrackerPlugin.Resolve;

namespace ItemTrackerPlugin.ViewData;

/// <summary>One item of the view with the place it is grouped under.</summary>
/// <param name="PlaceId">A location id, a ship geid or class, or a corpse key.</param>
/// <param name="Holding">The ledger holding the row stands for; null for an item only the screen showed.</param>
internal sealed record Row(RowKind Kind, string PlaceId, string PlaceLabel, JsonObject Json, ItemHolding? Holding = null);
