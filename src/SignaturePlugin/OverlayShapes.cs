using Ocrx.Sdk;

namespace SignaturePlugin;

/// <summary>Applies the user's chosen corner shape to the optional overlay sink.</summary>
internal static class OverlayShapes
{
    public const string Default = "default";
    public const string Rounded = "rounded";
    public const string Square = "square";

    private const int RoundedRadius = 6;
    private const int SquareRadius = 0;

    /// <summary>
    /// The selectable shapes and their display labels — the single source the settings spec is
    /// generated from, so the projected option list can never drift from what <see cref="Apply"/>
    /// understands.
    /// </summary>
    public static readonly IReadOnlyList<SettingsOption> Options =
    [
        new SettingsOption(Default, "Default"),
        new SettingsOption(Rounded, "Rounded corners"),
        new SettingsOption(Square, "Square corners"),
    ];

    /// <summary>The shape value in canonical form: trimmed and lower-cased, a null/blank reading as
    /// <see cref="Default"/>.</summary>
    public static string Normalize(string? shape) =>
        string.IsNullOrWhiteSpace(shape) ? Default : shape.Trim().ToLowerInvariant();

    /// <summary>Whether <paramref name="shape"/> (already normalized) is one this plugin can apply.</summary>
    public static bool IsKnown(string shape) =>
        Options.Any(option => string.Equals(option.Value, shape, StringComparison.Ordinal));

    /// <summary>
    /// Sets the corner radius. Default leaves the radius the base overlay carries (the SDK's 16 px
    /// pill, or whatever the user wrote in config.json), so choosing it never overrides a hand edit.
    /// </summary>
    public static void Apply(SignaturePluginConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var shape = Normalize(config.OverlayShape);
        if (!IsKnown(shape))
            throw new ArgumentException(
                $"Unsupported overlayShape '{config.OverlayShape}'. Use one of: {string.Join(", ", Options.Select(option => option.Value))}.",
                nameof(config.OverlayShape));

        if (OverlayOutput.Find(config) is not { } overlay) return;

        switch (shape)
        {
            case Rounded:
                overlay.CornerRadius = RoundedRadius;
                break;
            case Square:
                overlay.CornerRadius = SquareRadius;
                break;
        }
    }
}
