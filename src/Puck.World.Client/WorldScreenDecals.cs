using Puck.SdfVm;
using Puck.Text;

namespace Puck.World.Client;

/// <summary>
/// The glyph decals one world's text screens draw (<see cref="WorldScreenTextDecal"/>): one provider for every engine
/// screen slot, each answering the cells of the text its screen shows this frame through the world's own font catalog
/// and the ink colors bound in the world's own state mirror, or <see langword="null"/> for a screen showing no text. The
/// boot world's presentation and every world shown through a screen draw their text through one of these.
/// <para>A provider bakes a screen's cells once and keeps them while the text, the catalog and the bound colors hold;
/// <see cref="Reconcile"/> follows the delivered screen span and rebakes every screen. Slots within the span
/// include gaps so a removed text screen clears its decal even when a later screen takes its place.</para>
/// </summary>
public sealed class WorldScreenDecals {
    private readonly Func<PackedFontAtlasCatalog?> m_catalog;
    private readonly WorldBakedColors m_colors;
    private Dictionary<int, Func<SdfScreenDecalFrame?>> m_providers = [];
    private readonly Dictionary<int, (WorldScreenSource.Text Text, PackedFontAtlasCatalog Catalog, SdfScreenDecalFrame Frame)> m_cache = [];
    private readonly Func<int, WorldScreenSource.Text?> m_textAt;

    /// <summary>Initializes a new instance of the <see cref="WorldScreenDecals"/> class.</summary>
    /// <param name="textAt">The text a screen shows now, by screen index, or <see langword="null"/> for none.</param>
    /// <param name="catalog">The world's resolved font catalog, or <see langword="null"/> while it has none.</param>
    /// <param name="colors">The ink colors bound in the world's state mirror, which a moved binding rebakes.</param>
    /// <param name="screens">The screen indices that may show text, one past the highest
    /// (<see cref="WorldPlacementPolicy.ScreenSpan"/>).</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screens"/> is negative.</exception>
    public WorldScreenDecals(Func<int, WorldScreenSource.Text?> textAt, Func<PackedFontAtlasCatalog?> catalog, WorldBakedColors colors, int screens) {
        ArgumentNullException.ThrowIfNull(argument: textAt);
        ArgumentNullException.ThrowIfNull(argument: catalog);
        ArgumentNullException.ThrowIfNull(argument: colors);

        m_textAt = textAt;
        m_catalog = catalog;
        m_colors = colors;

        Reconcile(screens);
    }

    /// <summary>Gets the provider of every screen index that may show text, keyed by screen index.</summary>
    public IReadOnlyDictionary<int, Func<SdfScreenDecalFrame?>> Providers => m_providers;

    /// <summary>Follows the delivered screen span and rebakes its decals at the next bind.</summary>
    /// <param name="screens">One past the highest screen identity in the delivered scene.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="screens"/> is negative.</exception>
    public void Reconcile(int screens) {
        ArgumentOutOfRangeException.ThrowIfNegative(screens);
        if (screens != m_providers.Count) {
            // A delivery can arrive while a bind walks the old dictionary.
            // Keep that enumeration intact. Its callbacks still resolve the
            // current text, so a removed identity no longer returns a grid.
            var next = new Dictionary<int, Func<SdfScreenDecalFrame?>>(screens);
            for (var index = 0; index < screens; index++) {
                next.Add(index, m_providers.TryGetValue(index, out var held) ? held : Provider(index));
            }
            m_providers = next;
        }
        m_cache.Clear();
        m_colors.Begin();
    }

    private Func<SdfScreenDecalFrame?> Provider(int index) => () => Resolve(index);

    // This frame's cells of a screen's text, baked once and kept while its text, catalog and bound colors hold.
    private SdfScreenDecalFrame? Resolve(int index) {
        if (
            (m_textAt(arg: index) is not { } text) ||
            (m_catalog() is not { } catalog)
        ) {
            _ = m_cache.Remove(key: index);

            return null;
        }

        if (m_colors.TryTakeMove()) {
            m_cache.Clear();
            m_colors.Begin();
        }
        if (
            m_cache.TryGetValue(
                key: index,
                value: out var cached
            ) &&
            ReferenceEquals(
                objA: cached.Text,
                objB: text
            ) &&
            ReferenceEquals(
                objA: cached.Catalog,
                objB: catalog
            )
        ) {
            return cached.Frame;
        }

        var frame = WorldScreenTextDecal.Bake(
            catalog: catalog,
            colors: m_colors,
            text: text
        );

        m_cache[index] = (Text: text, Catalog: catalog, Frame: frame);

        return frame;
    }
}
