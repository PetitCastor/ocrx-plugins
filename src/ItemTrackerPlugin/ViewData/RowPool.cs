using System.Text.Json.Nodes;
using ItemTrackerPlugin.Resolve;

namespace ItemTrackerPlugin.ViewData;

/// <summary>
/// Pools identical items into one row, as the Dropped and Lost at death lists show them: eight
/// magazines left on one body are one line of 8, as in a station's kiosk. An item with parts stays a
/// row of its own, so each rifle keeps the detail that lists what hangs on it.
/// </summary>
internal static class RowPool
{
    /// <summary>The states from least to most in need of a look: a pooled row is only as sure as its least sure unit.</summary>
    private static readonly string[] Severity = ["verified", "deduced", "stale", "conflict"];

    public static IEnumerable<JsonObject> Pool(IEnumerable<Row> rows, HoldingResolver? resolver, int historyPerItem) =>
        rows.GroupBy(r => Key(r, resolver), StringComparer.Ordinal).Select(g => Merge(g.ToList(), historyPerItem));

    private static string Key(Row row, HoldingResolver? resolver) =>
        row.Holding is { Geid: { } geid } holding && resolver?.HasParts(holding) == true
            ? $"geid:{geid}"
            : $"class:{Text(row.Json, "itemClass") ?? Text(row.Json, "name")}";

    private static JsonObject Merge(List<Row> rows, int historyPerItem)
    {
        if (rows.Count == 1) return rows[0].Json;

        // Times are Iso-formatted, so the newest also sorts last as text.
        var newest = rows.MaxBy(r => Text(r.Json, "lastMove") ?? "", StringComparer.Ordinal)!.Json;
        var worst = rows.MaxBy(r => Rank(Text(r.Json, "state")))!.Json;
        var seen = rows.Select(r => Text(r.Json, "seenAt")).Where(t => t is not null).Max(StringComparer.Ordinal);

        // Unnamed items of one class share their history, so the same move can come from several rows.
        var history = rows.SelectMany(r => r.Json["history"]!.AsArray())
            .Where(m => m is not null)
            .DistinctBy(m => m!.ToJsonString(), StringComparer.Ordinal)
            .OrderByDescending(m => Text(m!, "at"), StringComparer.Ordinal)
            .Take(historyPerItem)
            .Select(m => m!.DeepClone())
            .ToArray();

        return new JsonObject
        {
            ["name"] = Text(newest, "name"),
            ["itemClass"] = Text(newest, "itemClass"),
            ["quantity"] = rows.Sum(r => r.Json["quantity"]!.GetValue<int>()),
            ["state"] = Text(worst, "state"),
            ["reason"] = Text(worst, "reason"),
            ["seenAt"] = seen,
            ["lastMove"] = Text(newest, "lastMove"),
            ["lastMoveType"] = Text(newest, "lastMoveType"),
            ["where"] = Text(newest, "where"),
            ["caveats"] = new JsonArray(rows.SelectMany(r => r.Json["caveats"]!.AsArray())
                .Select(c => c!.GetValue<string>()).Distinct(StringComparer.Ordinal)
                .Select(c => (JsonNode)JsonValue.Create(c)!).ToArray()),
            ["history"] = new JsonArray(history),
            ["category"] = Text(newest, "category"),
            ["bought"] = rows.Any(r => r.Json["bought"]!.GetValue<bool>()),
            ["purchase"] = rows.Select(r => r.Json["purchase"]).FirstOrDefault(p => p is not null)?.DeepClone(),
        };
    }

    /// <summary>A state this list does not know ranks above all: better to show it than hide it behind a sure one.</summary>
    private static int Rank(string? state) => Array.IndexOf(Severity, state) is var i and >= 0 ? i : Severity.Length;

    private static string? Text(JsonNode node, string key) => node[key]?.GetValue<string>();
}
