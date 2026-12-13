using Puck.SignedDistance;
using Puck.SdfVm;
using Puck.Text;
using System.Numerics;

namespace Puck.World.Client;

/// <summary>
/// The palettes and retained emissions kept by an owner that rebuilds its program so a rebuild reuses them: the static
/// rows <see cref="WorldPlacementStamper.EmitStatic"/> stamps, and the templates a rigid catalogue
/// (<see cref="WorldRigidAssets"/>) copies. Each creation's material ids live in an array kept by its id and refilled
/// once per emission, so an untinted creation's palette is registered once however many placements show it, or once an
/// instance for a creation whose paints read an instance's state (<see cref="WorldPlacementInstances"/>), and a warm
/// emission allocates no dictionary and no id array. An array is replaced only when its creation's palette changes
/// length. Each retained emission is held by what it was emitted for (a row, or a template's creation) with the key its
/// inputs made, and replays its instructions, profile tables, volumes and mesh draws while that key stands: a row's at
/// the palette ids it was emitted against, a template's wherever its own palette is registered now
/// (<see cref="SdfProgramBuilder.RetainEmission(SdfProgramBuilder.EmissionMark, int)"/>), so a palette registered before
/// it coming or going re-emits no template.
/// </summary>
public sealed class WorldStaticPalettes {
    private readonly Dictionary<(string Creation, int Instance), int[]> m_ids = [];
    private readonly HashSet<(string Creation, int Instance)> m_filled = [];

    // The retained emissions, by what each was emitted for: a static row (its WorldPlacement) or a template (its owner);
    // null for an owner whose last emission could not be retained.
    private readonly Puck.Abstractions.CodeDerivedTable<object, PlacedEmission?> m_emissions = new();

    // A retained emission's key: what its creation, text, isolation, palette, frame, seed, mesh scope and stamp were, and
    // for a template the root slot it rides (-1 for a static row). A template's palette moves with it, so its Material
    // is -1.
    internal readonly record struct EmissionKey(WorldPrototype Creation, PackedFontAtlasCatalog? Text, bool[]? Hidden, int Material, Vector3 Origin, Quaternion Rotation, ulong Seed, string? Scope, bool Meshes, CompiledPlacementStamp? Stamp, int Slot = -1) {
        // A template's key: its creation, text, isolation and root slot.
        public static EmissionKey Template(WorldPrototype creation, PackedFontAtlasCatalog? text, bool[]? hidden, int slot) =>
            new(Creation: creation, Hidden: hidden, Material: -1, Meshes: false, Origin: Vector3.Zero, Rotation: Quaternion.Identity, Scope: null, Seed: 0UL, Slot: slot, Stamp: null, Text: text);
    }
    // A retained emission with the volumes and mesh draws a row's emission added and the dynamic surfaces a template's
    // took.
    internal sealed record PlacedEmission(EmissionKey Key, SdfProgramBuilder.Emission Program, SdfVolume[] Volumes, SdfMeshDraw[] Draws, int Surfaces = 0);

    /// <summary>Starts an emission: every palette is registered again on its first use.</summary>
    public void Begin() => m_filled.Clear();
    /// <summary>Replays what an owner's retained emission wrote when its key stands and <paramref name="builder"/> takes
    /// it with the palette registered from <paramref name="paletteBase"/>
    /// (<see cref="SdfProgramBuilder.CanAppendEmission(SdfProgramBuilder.Emission, int)"/>).</summary>
    /// <param name="builder">The program builder the emission writes.</param>
    /// <param name="owner">What the emission was retained for.</param>
    /// <param name="key">The key the owner's inputs make now.</param>
    /// <param name="paletteBase">The first id of the palette just registered for the owner, or -1 for an owner whose
    /// emission replays only at the ids it was emitted at.</param>
    /// <param name="held">The emission replayed, which names the volumes, draws and surfaces it added.</param>
    /// <returns>Whether the emission was replayed.</returns>
    internal bool TryReplay(SdfProgramBuilder builder, object owner, in EmissionKey key, int paletteBase, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out PlacedEmission? held) {
        if (m_emissions.TryGetValue(key: owner, value: out held) && (held is not null) && (held.Key == key) && builder.CanAppendEmission(emission: held.Program, paletteBase: paletteBase)) {
            builder.AppendEmission(emission: held.Program, paletteBase: paletteBase);
            return true;
        }
        held = null;
        return false;
    }
    /// <summary>Holds an owner's emission for the next emission's <see cref="TryReplay"/>, in place of any it held, or
    /// forgets the one it held when the latest emission could not be retained.</summary>
    /// <param name="owner">What the emission was emitted for.</param>
    /// <param name="emission">The retained emission and its key, or <see langword="null"/> for none.</param>
    internal void Retain(object owner, PlacedEmission? emission) {
        if ((emission is not null) || m_emissions.TryGetValue(key: owner, value: out _)) { m_emissions.AddOrUpdate(key: owner, value: emission); }
    }
    /// <summary>Returns the array a creation's palette ids of one kind are written into, kept by the creation's id and
    /// replaced only when the palette's length changes; the caller fills it (<see cref="WorldPlacementStamper.FillPalette"/>).</summary>
    /// <param name="creation">The creation row.</param>
    /// <param name="kind">Which of the owner's palettes of the creation: an instance, or a negative kind of the owner's
    /// own (a template's).</param>
    /// <returns>The ids, as long as the creation's palette.</returns>
    internal int[] Ids(WorldPrototype creation, int kind) {
        var length = WorldPlacementStamper.PaletteLength(document: creation.EngineDocument);
        var key = (creation.Id.Value, kind);

        if (!m_ids.TryGetValue(key: key, value: out var ids) || (ids.Length != length)) {
            ids = new int[length];
            m_ids[key] = ids;
            _ = m_filled.Remove(item: key);
        }
        return ids;
    }
    /// <summary>Returns the material ids of an untinted creation's palette, registering it with
    /// <paramref name="builder"/> on its first use since <see cref="Begin"/>.</summary>
    /// <param name="builder">The program builder the emission writes.</param>
    /// <param name="colors">The colors the build bakes.</param>
    /// <param name="creation">The creation row.</param>
    /// <param name="instance">The instance whose state the creation's paints read
    /// (<see cref="WorldPlacementStamper.InstanceOf"/>), or -1 for a creation that reads none.</param>
    /// <returns>The ids, indexed like the creation's palette slots; valid until the next <see cref="Begin"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public int[] Resolve(SdfProgramBuilder builder, WorldBakedColors colors, WorldPrototype creation, int instance = -1) {
        ArgumentNullException.ThrowIfNull(argument: builder);
        ArgumentNullException.ThrowIfNull(argument: colors);
        ArgumentNullException.ThrowIfNull(argument: creation);

        var length = WorldPlacementStamper.PaletteLength(document: creation.Document);
        var key = (creation.Id.Value, instance);

        if (
            !m_ids.TryGetValue(
                key: key,
                value: out var ids
            ) ||
            (ids.Length != length)
        ) {
            ids = new int[length];
            m_ids[key] = ids;
            _ = m_filled.Remove(item: key);
        }
        if (m_filled.Add(item: key)) {
            WorldPlacementStamper.FillPalette(
                builder: builder,
                colors: colors,
                document: creation.Document,
                ids: ids,
                instance: instance,
                tint: null
            );
        }

        return ids;
    }
}
