using System.Globalization;

namespace SignaturePlugin;

/// <summary>Sets how opaque the overlay's background is, as a percentage; the text always stays fully opaque.</summary>
/// <remarks>
/// Only the background: the SDK's overlay has a background alpha and nothing for the text, so a
/// see-through text would need an SDK change first.
/// </remarks>
internal static class OverlayOpacities
{
    public const int Min = 0;
    public const int Max = 100;

    /// <summary>88 %: the SDK's own background alpha of 224, which every overlay drew before this setting existed.</summary>
    public const int Default = 88;

    /// <summary>The percentage clamped into the slider's range, so a hand-edited out-of-range config
    /// value degrades to the nearest valid opacity instead of failing the overlay.</summary>
    public static int Normalize(int percent) => Math.Clamp(percent, Min, Max);

    /// <summary>Parses an edit forwarded by the engine; false when it is not a whole percentage in range.</summary>
    public static bool TryParse(string? value, out int percent) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out percent)
        && percent is >= Min and <= Max;

    /// <summary>The 0–255 alpha for a percentage, rounded to the nearest step: 88 gives 224.</summary>
    public static int ToAlpha(int percent) =>
        (int)Math.Round(Normalize(percent) * 255 / 100.0, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Writes the background alpha — except at the default, which leaves the one the base overlay
    /// carries: the SDK's 224 as shipped, or a <c>backgroundAlpha</c> the user wrote in config.json
    /// before this setting existed, which would otherwise be silently replaced.
    /// </summary>
    public static void Apply(SignaturePluginConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (Normalize(config.OverlayOpacity) == Default) return;
        if (OverlayOutput.Find(config) is not { } overlay) return;
        overlay.BackgroundAlpha = ToAlpha(config.OverlayOpacity);
    }
}
