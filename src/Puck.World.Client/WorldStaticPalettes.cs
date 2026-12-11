using Puck.SignedDistance;
using Puck.SdfVm;
using Puck.Text;
using System.Numerics;

namespace Puck.World.Client;

/// <summary>
/// The palettes and placement emissions kept by the owner that rebuilds its static program
/// (<see cref="WorldPlacementStamper.EmitStatic"/>) so a rebuild reuses them: each creation's material ids live in an
/// array kept by its id and refilled once per emission, so an untinted creation's palette is registered once however
/// many placements show it, or once an instance for a creation whose paints read an instance's state
/// (<see cref="WorldPlacementInstances"/>), and a warm emission allocates no dictionary and no id array. An array is replaced only when
/// its creation's palette changes length. Unchanged immutable placement rows replay their retained instructions,
/// profile tables, volumes and mesh draws while their palette ids, resolved frame and isolation stand.
/// </summary>
public sealed class WorldStaticPalettes {
    private readonly Dictionary<(string Creation, int Instance), int[]> m_ids = [];
    private readonly HashSet<(string Creation, int Instance)> m_filled = [];

    internal readonly Puck.Abstractions.CodeDerivedTable<WorldPlacement, PlacedEmission> Emissions = new();

    internal readonly record struct EmissionKey(WorldPrototype Creation, PackedFontAtlasCatalog? Text, bool[]? Hidden, int Material, Vector3 Origin, Quaternion Rotation, ulong Seed, string? Scope, bool Meshes, CompiledPlacementStamp Stamp);
    internal sealed record PlacedEmission(EmissionKey Key, SdfProgramBuilder.Emission Program, SdfVolume[] Volumes, SdfMeshDraw[] Draws);

    /// <summary>Starts an emission: every palette is registered again on its first use.</summary>
    public void Begin() => m_filled.Clear();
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
