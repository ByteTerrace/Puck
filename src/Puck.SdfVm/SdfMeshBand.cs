using System.Numerics;
using Puck.Maths;

namespace Puck.SdfVm;

/// <summary>
/// Which of a bake group's two resident detail tiers one draw stands for, so each view draws the group at the detail its
/// own pixels need rather than at the tier the residency's finest view demands: the group's finer tier
/// (<see cref="SdfMeshBandRole.Fine"/>) or its floor, the mesh at its coarsest tier that the bake keeps beside the finer
/// one (<see cref="SdfMeshBandRole.Floor"/>, <c>SdfMeshPathBake.Group.KeptFloor</c>). A raster pass's draw selection
/// (<c>sdfSelectionBandKeeps</c>, <c>frame/sdf-mesh-selection.hlsli</c>) draws the floor where its cell projects to at
/// most <see cref="SdfMeshTier.PixelShare"/> of a display pixel over the nearest point of the group's sphere (a view), or
/// to at most that share of a texel (a shadow cascade), and the finer tier everywhere else.
/// <para>The invariant: in every pass, each placement of a banded group draws exactly one of its two tiers. Both tiers'
/// entries carry the same sphere and the same floor cell, and the kernel decides from those words and the draw's pose
/// alone, so the two answers are each other's complement bit for bit; a fine draw yields to its floor only while every
/// one of the floor's entries (<see cref="FloorEntry"/>, <see cref="FloorEntries"/>) shows its mesh, so a floor still
/// landing leaves the finer tier drawn and never a hole. A band lives in its look's entries, which every placement of
/// the look shares, so both tiers of every placement read one look's sphere and pixel. <c>SdfMeshDresser</c> is the one
/// writer of bands: it gives a look's entries a band only where the bake keeps a floor of the group's own shape beside a
/// finer tier it draws, and every entry of the look takes the same sphere and cell.</para>
/// <para>Presentation only: a band chooses which resident mesh a pass rasterizes and reaches no simulation state.</para>
/// </summary>
/// <param name="Role">Which tier the draw stands for; <see cref="SdfMeshBandRole.None"/> for a draw every pass draws.</param>
/// <param name="Center">The center of the sphere the band decides by, in the draw's object space: the center of the box
/// holding both tiers' meshes.</param>
/// <param name="Radius">The sphere's radius, in object units: half the diagonal of that box.</param>
/// <param name="Pixel">The display pixel, in object units at the sphere's nearest point, at and under which the floor
/// stands: the floor's cell over <see cref="SdfMeshTier.PixelShare"/>.</param>
/// <param name="FloorEntry">For a fine draw, the first look entry of its look's floor; zero otherwise.</param>
/// <param name="FloorEntries">For a fine draw, how many entries its look's floor takes; zero otherwise.</param>
public readonly record struct SdfMeshBand(SdfMeshBandRole Role, Vector3 Center, float Radius, float Pixel, int FloorEntry, int FloorEntries) {
    /// <summary>Gets the band of a draw every pass draws.</summary>
    public static SdfMeshBand None => default;

    /// <summary>Returns the band both tiers of one placement share, before each takes its role: the sphere about the box
    /// holding both meshes, and the floor's cell as the pixel it stands at: the cell of the lattice its contour was
    /// actually drawn on (<see cref="SdfMesh.BakeCell"/>, its largest side), which a floor whose lattice is capped at
    /// its samples holds finer than its tier's rung, or the rung's cell for a floor that records none.</summary>
    /// <param name="low">The least corner of the box holding both tiers' meshes, in object space.</param>
    /// <param name="high">The greatest corner of that box.</param>
    /// <param name="floor">The floor's mesh.</param>
    /// <param name="floorTier">The floor's tier (<see cref="SdfMeshTier"/>).</param>
    /// <returns>The band, its role <see cref="SdfMeshBandRole.None"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="floor"/> is <see langword="null"/>.</exception>
    public static SdfMeshBand Of(Vector3 low, Vector3 high, SdfMesh floor, int floorTier) {
        ArgumentNullException.ThrowIfNull(argument: floor);

        var cell = VectorFunctions.MaxComponent(value: floor.BakeCell);

        return new(
            Center: ((low + high) * 0.5f),
            FloorEntry: 0,
            FloorEntries: 0,
            Pixel: (((cell > 0f) ? cell : SdfMeshTier.Cell(tier: floorTier)) / SdfMeshTier.PixelShare),
            Radius: (0.5f * Vector3.Distance(value1: low, value2: high)),
            Role: SdfMeshBandRole.None
        );
    }

    /// <summary>Gets whether the draw stands for a group's floor, which only a pass that can take the floor draws: no
    /// static scene, trace or other consumer of the placement's surface counts it beside the finer tier.</summary>
    public bool IsFloor => (Role == SdfMeshBandRole.Floor);

    /// <summary>Writes the band's words into a look entry's band field (<see cref="SdfMeshRecord.EntryBandWord"/>): the
    /// sphere's center and radius as floats, the pixel as a float, positive for a fine draw, negative for a floor and zero
    /// for none, then the floor's first entry and entry count.</summary>
    /// <param name="words">The band field, <see cref="SdfMeshRecord.BandWords"/> words.</param>
    public void Write(Span<uint> words) {
        var pixel = Role switch {
            SdfMeshBandRole.Fine => Pixel,
            SdfMeshBandRole.Floor => -Pixel,
            _ => 0f,
        };

        words[0] = BitConverter.SingleToUInt32Bits(value: Center.X);
        words[1] = BitConverter.SingleToUInt32Bits(value: Center.Y);
        words[2] = BitConverter.SingleToUInt32Bits(value: Center.Z);
        words[3] = BitConverter.SingleToUInt32Bits(value: Radius);
        words[4] = BitConverter.SingleToUInt32Bits(value: pixel);
        words[5] = unchecked((uint)FloorEntry);
        words[6] = unchecked((uint)FloorEntries);
    }
}
/// <summary>Which of a bake group's resident tiers a draw stands for (<see cref="SdfMeshBand"/>).</summary>
public enum SdfMeshBandRole : byte {
    /// <summary>No band: every pass draws the draw.</summary>
    None = 0,
    /// <summary>The group's finer tier, drawn wherever its floor does not stand.</summary>
    Fine = 1,
    /// <summary>The group's floor, drawn only where it stands.</summary>
    Floor = 2,
}
