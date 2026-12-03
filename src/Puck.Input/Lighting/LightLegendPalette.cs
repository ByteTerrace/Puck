using Puck.Abstractions.Lighting;

namespace Puck.Input.Lighting;

/// <summary>
/// Maps each <see cref="BindCategory"/> to the lamp color that represents it, plus the incidental colors the
/// composer layers use (the faint idle wash on unbound keys, the held-modifier highlight, the activation flash,
/// and the availability dim factor). Data-tunable: start from <see cref="CreateDefault"/> and override any entry
/// with <see cref="WithCategory"/> — a host can drive the whole palette from a document field.
/// </summary>
public sealed class LightLegendPalette {
    private readonly LampColor[] m_byCategory;

    private LightLegendPalette(
        LampColor[] byCategory,
        LampColor flash,
        LampColor idle,
        LampColor modifier,
        float unavailableScale
    ) {
        m_byCategory = byCategory;
        Flash = flash;
        Idle = idle;
        Modifier = modifier;
        UnavailableScale = unavailableScale;
    }

    /// <summary>Gets the color a key's command flashes toward when it fires this tick (the activation layer).</summary>
    public LampColor Flash { get; }
    /// <summary>Gets the very faint wash painted on a key that is not bound (or off, if its intensity is zero).</summary>
    public LampColor Idle { get; }
    /// <summary>Gets the highlight painted on a held chord-modifier key.</summary>
    public LampColor Modifier { get; }
    /// <summary>Gets the intensity multiplier (0..1) applied to a bound-but-unavailable key.</summary>
    public float UnavailableScale { get; }

    /// <summary>Gets the color for a category.</summary>
    /// <param name="category">The category to look up.</param>
    /// <returns>The category's lamp color.</returns>
    public LampColor ColorFor(BindCategory category) {
        var index = ((int)category);

        return (((index >= 0) && (index < m_byCategory.Length))
            ? m_byCategory[index]
            : Idle
        );
    }
    /// <summary>Builds a palette from a host's own layer colors, every category unlit until
    /// <see cref="WithCategory"/> gives it one.</summary>
    /// <param name="idle">The color of an unbound key.</param>
    /// <param name="flash">The color an activation flash starts from.</param>
    /// <param name="modifier">The color of a held chord modifier's key.</param>
    /// <param name="unavailableScale">The brightness an unavailable bind keeps, clamped to <c>[0, 1]</c>.</param>
    /// <returns>The palette.</returns>
    public static LightLegendPalette Create(LampColor idle, LampColor flash, LampColor modifier, float unavailableScale) {
        return new LightLegendPalette(
            byCategory: new LampColor[Enum.GetValues<BindCategory>().Length],
            flash: flash,
            idle: idle,
            modifier: modifier,
            unavailableScale: Math.Clamp(
                max: 1f,
                min: 0f,
                value: unavailableScale
            )
        );
    }
    /// <summary>Gets the unlit palette used when the host has not supplied colors.</summary>
    public static LightLegendPalette CreateDefault() => Default;

    private static LightLegendPalette Default { get; } = Create(LampColor.Off, LampColor.Off, LampColor.Off, 1f);

    /// <summary>Returns a copy of this palette with one category's color replaced.</summary>
    /// <param name="category">The category to override.</param>
    /// <param name="color">The new color for that category.</param>
    /// <returns>A new palette; this instance is unchanged.</returns>
    public LightLegendPalette WithCategory(BindCategory category, LampColor color) {
        var byCategory = ((LampColor[])m_byCategory.Clone());
        var index = ((int)category);

        if (
            (index >= 0) &&
            (index < byCategory.Length)
        ) {
            byCategory[index] = color;
        }

        return new LightLegendPalette(
            byCategory: byCategory,
            flash: Flash,
            idle: Idle,
            modifier: Modifier,
            unavailableScale: UnavailableScale
        );
    }
}
