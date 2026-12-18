using Ocrx.Sdk;
using Ocrx.Sdk.Forms;

namespace SignaturePlugin;

/// <summary>Applies the user's chosen colour set — text, background and outline — to the optional overlay sink.</summary>
/// <remarks>
/// A fixed list rather than free colours: the SDK's settings form has no colour field, and a text
/// field holding <c>#B8F2FF</c> is a poor picker. A new set is one line in <see cref="Options"/>
/// and one case in <see cref="Apply"/>.
/// </remarks>
internal static class OverlayColors
{
    public const string Default = "default";
    public const string Citizen = "citizen";
    public const string Retro = "retro";

    /// <summary>
    /// The selectable colour sets and their display labels — the single source the settings spec is
    /// generated from, so the projected option list can never drift from what <see cref="Apply"/>
    /// understands.
    /// </summary>
    public static readonly IReadOnlyList<SelectOption> Options =
    [
        new SelectOption(Default, "Default"),
        new SelectOption(Citizen, "Star Citizen"),
        new SelectOption(Retro, "Retro"),
    ];

    /// <summary>The colour value in canonical form: trimmed and lower-cased, a null/blank reading as
    /// <see cref="Default"/>.</summary>
    public static string Normalize(string? color) =>
        string.IsNullOrWhiteSpace(color) ? Default : color.Trim().ToLowerInvariant();

    /// <summary>
    /// The colour set a saved config puts in effect: its canonical form when known, else <see cref="Default"/>.
    /// A value hand-typed into config.json that this version does not know falls back rather than
    /// stopping the plugin at startup, as an out-of-range size clamps. An edit is still checked with
    /// <see cref="IsKnown"/> and refused, never resolved.
    /// </summary>
    public static string Resolve(string? color)
    {
        var normalized = Normalize(color);
        return IsKnown(normalized) ? normalized : Default;
    }

    /// <summary>Whether <paramref name="color"/> (already normalized) is one this plugin can apply.</summary>
    public static bool IsKnown(string color) =>
        Options.Any(option => string.Equals(option.Value, color, StringComparison.Ordinal));

    /// <summary>
    /// Sets the colours. Default leaves the ones the base overlay carries (white on #111827 as
    /// shipped, or whatever the user wrote in config.json), so choosing it never overrides a hand edit.
    /// </summary>
    public static void Apply(SignaturePluginConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var color = Resolve(config.OverlayColor);

        if (OverlayOutput.Find(config) is not { } overlay) return;

        switch (color)
        {
            case Citizen:
                Paint(overlay, foreground: "#B8F2FF", background: "#071D2B", border: "#32BDE6", borderWidth: 2);
                break;
            case Retro:
                Paint(overlay, foreground: "#FFEF5A", background: "#1A1435", border: "#6B5BA8", borderWidth: 1);
                break;
        }
    }

    private static void Paint(OverlaySpec overlay, string foreground, string background, string border, int borderWidth)
    {
        overlay.ForegroundColor = foreground;
        overlay.BackgroundColor = background;
        overlay.BorderColor = border;
        overlay.BorderWidth = borderWidth;
    }
}
