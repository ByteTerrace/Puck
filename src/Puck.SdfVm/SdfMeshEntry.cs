using System.Runtime.CompilerServices;

namespace Puck.SdfVm;

/// <summary>
/// What a look decides for one piece slot of its owner: the piece of its mesh the slot draws, the look's material, the
/// tier the mesh was baked at, the mesh the irradiance volume traces in the placement's place and the detail band. A draw
/// names its look through an entry
/// (<see cref="SdfMeshDraw.Entry"/>), so every placement of a bake group shares its group's entries and a change of look
/// rewrites those entries, never the placements' rows (<see cref="SdfMeshRows"/>, <c>SdfMeshDresser</c>). A draw that
/// names no entry holds its own look (<see cref="SdfMeshDraw.OwnLook"/>), and the tables give it an entry of its own.
/// <para>
/// An entry with no mesh is empty: a slot past its look's pieces, which draws nothing and counts as neither drawn nor
/// absent. An entry names a piece, never a chunked mesh. Two entries are equal when they name the same mesh and trace by
/// reference and agree in every value. A draw's picking identity is its own, never its entry's: a group drawn once in
/// pieces, whose identity names the piece, draws each piece by a row its dresser binds for that piece.
/// </para>
/// </summary>
public readonly struct SdfMeshEntry : IEquatable<SdfMeshEntry> {
    /// <summary>Initializes a new instance of the <see cref="SdfMeshEntry"/> struct.</summary>
    /// <param name="mesh">The piece the slot draws, never a chunked mesh, or <see langword="null"/> for an empty
    /// slot.</param>
    /// <param name="material">The look's material word: the offset that takes its mesh's triangle ids onto the
    /// appearance, which a draw's own material word (<see cref="SdfMeshDraw.Material"/>) offsets in turn.</param>
    /// <param name="tier">The detail tier the mesh was baked at, or -1 for a mesh no bake tiered.</param>
    /// <param name="trace">The mesh the irradiance volume's static scene holds in the placement's place, or
    /// <see langword="null"/> for the drawn mesh (<see cref="SdfMeshDraw.Trace"/>).</param>
    /// <param name="piece">Which piece of its look's mesh the slot draws (<see cref="SdfMeshDraw.Piece"/>).</param>
    /// <param name="band">The detail band the slot stands in (<see cref="SdfMeshBand"/>).</param>
    /// <exception cref="ArgumentException"><paramref name="mesh"/> has chunks.</exception>
    public SdfMeshEntry(SdfMesh? mesh, int material = 0, int tier = -1, SdfMesh? trace = null, int piece = 0, SdfMeshBand band = default) {
        Mesh = ((mesh is null) ? null : SdfMesh.RequirePiece(mesh: mesh, paramName: nameof(mesh)));
        Material = material;
        Tier = tier;
        Trace = trace;
        Piece = piece;
        Band = band;
    }

    /// <summary>Gets the empty entry: a slot past its look's pieces.</summary>
    public static SdfMeshEntry Empty => new(mesh: null);

    /// <summary>Gets the piece the slot draws, or <see langword="null"/> for an empty slot.</summary>
    public SdfMesh? Mesh { get; }
    /// <summary>Gets the look's material word.</summary>
    public int Material { get; }
    /// <summary>Gets the detail tier the mesh was baked at, or -1.</summary>
    public int Tier { get; }
    /// <summary>Gets the mesh the irradiance volume traces in the placement's place, or <see langword="null"/>.</summary>
    public SdfMesh? Trace { get; }
    /// <summary>Gets which piece of its look's mesh the slot draws.</summary>
    public int Piece { get; }
    /// <summary>Gets the detail band the slot stands in.</summary>
    public SdfMeshBand Band { get; }
    /// <summary>Gets whether the slot draws nothing because it lies past its look's pieces.</summary>
    public bool IsEmpty => (Mesh is null);

    /// <summary>Returns whether a draw of either entry shows the same surface: the same mesh by reference. Every other
    /// field changes what a pass selects or shades, not which surface it draws, so it starts no new history.</summary>
    /// <param name="other">The entry to compare.</param>
    /// <returns>Whether the surfaces are one.</returns>
    public bool SameSurface(in SdfMeshEntry other) => ReferenceEquals(objA: Mesh, objB: other.Mesh);

    /// <inheritdoc/>
    public bool Equals(SdfMeshEntry other) =>
        ReferenceEquals(objA: Mesh, objB: other.Mesh) && (Material == other.Material) && (Tier == other.Tier) && ReferenceEquals(objA: Trace, objB: other.Trace) &&
        (Piece == other.Piece) && (Band == other.Band);
    /// <inheritdoc/>
    public override bool Equals(object? obj) => ((obj is SdfMeshEntry other) && Equals(other: other));
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(RuntimeHelpers.GetHashCode(o: Mesh), Material, Tier, RuntimeHelpers.GetHashCode(o: Trace), Piece, Band);
    /// <summary>Returns whether two entries are equal.</summary>
    /// <param name="left">The first entry.</param>
    /// <param name="right">The second entry.</param>
    /// <returns>Whether they are equal.</returns>
    public static bool operator ==(SdfMeshEntry left, SdfMeshEntry right) => left.Equals(other: right);
    /// <summary>Returns whether two entries differ.</summary>
    /// <param name="left">The first entry.</param>
    /// <param name="right">The second entry.</param>
    /// <returns>Whether they differ.</returns>
    public static bool operator !=(SdfMeshEntry left, SdfMeshEntry right) => !left.Equals(other: right);
}
