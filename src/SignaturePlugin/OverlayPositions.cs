using Ocrx.Sdk;
using Ocrx.Sdk.Forms;

namespace SignaturePlugin;

/// <summary>Applies the user's chosen overlay position to the optional overlay sink.</summary>
internal static class OverlayPositions
{
    public const string TopCenter = "topcenter";

    /// <summary>
    /// The selectable positions and their display labels — one per <see cref="OverlayAnchor"/> value
    /// except Custom, since this plugin never projects raw X/Y. The single source the settings spec
    /// is generated from, so the projected option list can never drift from what <see cref="Apply"/>
    /// understands.
    /// </summary>
    public static readonly IReadOnlyList<SelectOption> Options =
    [
        new SelectOption("topleft", "Top Left"),
        new SelectOption(TopCenter, "Top Center"),
        new SelectOption("topright", "Top Right"),
        new SelectOption("middleleft", "Middle Left"),
        new SelectOption("center", "Center"),
        new SelectOption("middleright", "Middle Right"),
        new SelectOption("bottomleft", "Bottom Left"),
        new SelectOption("bottomcenter", "Bottom Center"),
        new SelectOption("bottomright", "Bottom Right"),
    ];

    /// <summary>The position value in the canonical form <see cref="Apply"/> and <see cref="Options"/>
    /// compare against: trimmed and lower-cased, defaulting a null/blank to <see cref="TopCenter"/>.</summary>
    public static string Normalize(string? position) =>
        string.IsNullOrWhiteSpace(position) ? TopCenter : position.Trim().ToLowerInvariant();

    /// <summary>
    /// The position a saved config puts in effect: its canonical form when known, else <see cref="TopCenter"/>.
    /// A value hand-typed into config.json that this version does not know falls back rather than
    /// stopping the plugin at startup, as an out-of-range size clamps. An edit is still checked with
    /// <see cref="IsKnown"/> and refused, never resolved.
    /// </summary>
    public static string Resolve(string? position)
    {
        var normalized = Normalize(position);
        return IsKnown(normalized) ? normalized : TopCenter;
    }

    /// <summary>Whether <paramref name="position"/> (already normalized) is one this plugin can apply.</summary>
    public static bool IsKnown(string position) =>
        Options.Any(option => string.Equals(option.Value, position, StringComparison.Ordinal));

    public static void Apply(SignaturePluginConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var position = Resolve(config.Position);

        if (OverlayOutput.Find(config) is not { } overlay) return;

        overlay.Anchor = Enum.Parse<OverlayAnchor>(position, ignoreCase: true);
    }
}
