using System.Runtime.CompilerServices;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>The delivered field rows that every state view in one process handed one authority's own tick runs
/// shares, so the authority's lattice changes are applied once however many views read them (a local presentation and
/// a portal mirror of the world it stands in).</summary>
/// <remarks>
/// <para>An authority's catalog (<see cref="WorldFieldCatalog"/>) names this image: runs carrying a nonzero
/// <see cref="WorldFieldChanges.Serial"/> are the authority's own tick takes under that catalog, handed on whole to every
/// stream that discloses every field (its full local presentation and any session stream reading every field whole),
/// in tick order on each stream. A view binds a field to the image's row when it applies a full image under the catalog,
/// and from then on a delivery writes a bound row only when its serial is past the row's last (<c>Through</c>): the first
/// view to apply a tick's runs writes them, and every other view handed the same runs reads what that one wrote.</para>
/// <para><b>Invariant: a bound row holds the authority's values as of its last serial.</b> Enforced by
/// <see cref="WorldDocumentStateView"/>'s one write seam, the only writer: it binds only on a full image, which writes
/// every cell of a row that is behind it; under <see cref="Gate"/> it advances a bound row only by a full image ordered
/// after the row's (by serial, then by primer sequence, so a primer after a restore or after writes since the last take
/// replaces that take, and an older queued primer never rolls the row back; the authority renews its catalog, and so
/// this image, before the serial could wrap)
/// or by the tick take right after the row's (tick takes move the serial by one, and a primer carries the serial of the
/// last take it holds); reads take <see cref="Gate"/> after the view's lock, the order writes take them in, and a row
/// refuses a read or write outside it (<see cref="WorldFieldCells.ReadRaw"/>); and a delivery that cannot advance a row
/// so (runs without a serial, a
/// disclosed or decoded stream's, or a take after a gap in the view's own stream) first gives the view a copy of the row
/// it owns, so the shared row is never advanced past a take it lacks.</para>
/// <para>Where it stops: every view sharing a row reads the newest values any of them applied, so a view whose replay
/// runs behind another's reads values up to that other's tick. Field rows carry no clock and no interpolation, so no
/// reader pairs them with its own tick; each view keeps its own clocks and document rows.</para>
/// </remarks>
public sealed class WorldFieldImage {
    [Puck.SideTable(reason: "attaches the delivered rows readers share to the authority catalog naming them, which no code derives from the catalog")]
    private static readonly ConditionalWeakTable<WorldFieldCatalog, WorldFieldImage> Images = new();

    private readonly WorldFieldCells?[] m_rows;

    private WorldFieldImage(int fields) => m_rows = new WorldFieldCells?[fields];

    /// <summary>Gets the lock every read and write of the image's rows takes.</summary>
    public Lock Gate { get; } = new();

    /// <summary>Returns the image an authority catalog names, made on first request and kept while the catalog
    /// lives.</summary>
    /// <param name="catalog">The authority's catalog.</param>
    /// <returns>The image.</returns>
    public static WorldFieldImage Of(WorldFieldCatalog catalog) {
        ArgumentNullException.ThrowIfNull(argument: catalog);
        return Images.GetValue(key: catalog, createValueCallback: static catalog => new WorldFieldImage(fields: catalog.Count));
    }

    // Numbers each delivery that writes the image's rows, which opens one frame of each row's change journal. Called
    // under Gate.
    internal ulong NextDelivery() => ++m_delivery;
    private ulong m_delivery;

    // Returns the shared row of one catalog ordinal for a view whose field has this lattice, making it when the image
    // holds none, or null when the image's row has another shape. Called under Gate.
    internal WorldFieldCells? Bind(int ordinal, WorldFieldLatticeDefinition lattice) {
        if (((uint)ordinal) >= ((uint)m_rows.Length)) { return null; }
        if (m_rows[ordinal] is { } held) { return ((held.Lattice == lattice) ? held : null); }
        return (m_rows[ordinal] = new WorldFieldCells(gate: Gate, lattice: lattice));
    }
}
