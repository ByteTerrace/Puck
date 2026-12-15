namespace Puck.SdfVm;

/// <summary>
/// The word layouts of a residency's draw records and look entries, which the tables write (<c>SdfMeshRegion</c>) and the
/// mesh, surface and views passes read (<c>frame/sdf-mesh.hlsli</c>); <see cref="SdfIsaHlsl"/> writes every offset and
/// flag into the kernels.
/// <para>
/// A record (<see cref="DrawWords"/> words) holds what one copy alone decides: its pose (<see cref="PoseWords"/> words),
/// the material its look's material is offset by (<see cref="MaterialWord"/>, a copy's palette offset), the look entry it
/// draws (<see cref="EntryWord"/>), its flags and object key, the frame slot or -1, the carry every world position and
/// normal the draw resolves goes through last (a unit rotation quaternion, a translation, then the uniform scale a
/// position takes before the translation), the world-space clip plane (<c>dot(n, x) + d</c>, a point with a negative value
/// not drawn; all zeros draws everything), the handle of the heights the draw is displaced by
/// (<see cref="DisplacementWord"/>), its edge key, bend and thinning, its selection flags, its generation, and its bound
/// words (<see cref="BoundWord"/>): the object-space growth its deformation adds to its look's box, or a skinned draw's
/// placed world bound. No record holds a mesh word, a box of its look's or a detail band: a change of look rewrites the
/// look's entries and no record.
/// </para>
/// <para>
/// An entry (<see cref="EntryWords"/> words) holds what a look decides for one piece slot of its owner (a bake group's
/// placements share their group's entries; a copy's own mesh, a host draw and every row of an undressed list own one):
/// the piece's mesh words, its attribute flags and state (<see cref="EntryShowsFlag"/>, <see cref="EntryEmptyFlag"/>),
/// the look's material, the entry's generation, the piece's object-space box and the detail band. A record names its
/// entry by its index plus one, so a record of zeros names none, and an index past the entry table reads as empty: no
/// reader can address a garbage entry.
/// </para>
/// <para>
/// A draw with a frame slot rides it: its object-to-world transform is the slot's row of the frame's dynamic transforms
/// (position and orientation) at the scale its record holds (<see cref="ScaleWord"/>), so a body that moves rewrites its
/// slot's row and no record. A draw with no frame slot holds its affine matrix in its pose words. Every reader derives a
/// draw's world box the same way (<c>SdfMeshRegion.ReadBox</c>, <c>sdfSelectionBox</c>): its entry's object box grown by
/// its record's bound words, then placed by its pose and carry, except a skinned draw, whose record holds the placed
/// bound its tables write as its members move.
/// </para>
/// </summary>
public static class SdfMeshRecord {
    /// <summary>The leading pose words, also the compact previous-pose stride: a draw with no frame slot holds its
    /// row-vector object-to-world matrix's three basis rows and then its translation (each three words, the matrix's
    /// fourth column being 0, 0, 0, 1); a draw riding its frame slot holds its scale (<see cref="ScaleWord"/>) and
    /// zeros.</summary>
    public const int PoseWords = 12;
    /// <summary>The pose word a draw riding its frame slot holds its uniform scale in, as a float: the length its
    /// object-space unit takes in the world before the carry.</summary>
    public const int ScaleWord = 0;
    /// <summary>The words of one draw's record.</summary>
    public const int DrawWords = 52;
    /// <summary>The material the draw's look's material (<see cref="EntryMaterialWord"/>) is offset by: a placed copy's
    /// palette offset, zero for a group drawn once, and the whole material of a draw that owns its entry, whose entry's
    /// material is zero.</summary>
    public const int MaterialWord = 12;
    /// <summary>The look entry the draw draws, plus one: zero names none, which draws nothing.</summary>
    public const int EntryWord = 13;
    /// <summary>The draw's flags (<see cref="WorldMaterialFlag"/>, <see cref="ClipFlag"/>, <see cref="BendFlag"/>,
    /// <see cref="ThinFlag"/>) in its low bits, and the draw's object key from <see cref="ObjectKeyShift"/> up.</summary>
    public const int FlagsWord = 14;
    /// <summary>The dynamic-transform slot the draw rides and whose frame the mesh is stored in, or -1.</summary>
    public const int FrameSlotWord = 15;
    /// <summary>The first of the carry rotation's four words (x, y, z, w).</summary>
    public const int CarryRotationWord = 16;
    /// <summary>The first of the carry translation's three words.</summary>
    public const int CarryTranslationWord = 20;
    /// <summary>The carry's uniform scale, as a float: one for a draw drawn where it stands.</summary>
    public const int CarryScaleWord = 23;
    /// <summary>The first of the clip plane's four words (the normal, then the offset).</summary>
    public const int ClipPlaneWord = 24;
    /// <summary>The handle, in the frame's sampled table (<see cref="SdfFrameSampled"/>), of the heights a height field's
    /// draw displaces its baked reference by, or <see cref="SdfFrameSampled.None"/> for a draw drawn as it was
    /// baked.</summary>
    public const int DisplacementWord = 28;
    /// <summary>The draw's edge key (<c>SdfMeshDraw.EdgeKey</c>), at most <see cref="ObjectKeyMask"/>: what a view's edge
    /// search writes into the visibility record and compares to find <c>edge.object</c> boundaries, distinct across
    /// separately baked groups of one object while <see cref="FlagsWord"/>'s object key keeps the whole object as one for
    /// field proximity.</summary>
    public const int EdgeKeyWord = 29;
    /// <summary>The flow material index, full-weight local height, and maximum local displacement.</summary>
    public const int BendWord = 30;
    /// <summary>The first of a thinned draw's two words (<see cref="ThinFlag"/>, <c>SdfMeshThin</c>): its rank and the
    /// share of its margin it shrinks over, each a 16-bit unorm, rank low; then the band's near and far distances in
    /// metres, each a half float, near low.</summary>
    public const int ThinWord = 33;
    /// <summary>The draw's selection flags: <see cref="UnboxedFlag"/>, <see cref="GlassFlag"/>,
    /// <see cref="WindingFlag"/>, <see cref="DynamicFlag"/>, <see cref="SlotBoxFlag"/>, <see cref="NoShadowFlag"/>,
    /// <see cref="PreviewFlag"/>, <see cref="SkinBoundFlag"/>, <see cref="FarOverlayFlag"/> and the audience from <see cref="AudienceShift"/>.</summary>
    public const int SelectionFlagsWord = 35;
    /// <summary>The draw's generation: nonzero, stepped by every change of what copy, slot interpretation, clip, carry,
    /// flags or entry index the row draws (<c>SdfMeshHistory.Observe</c>). Every history keys on it plus its entry's
    /// (<see cref="EntryGenerationWord"/>), one surface generation (<c>sdfMeshSurfaceGeneration</c>).</summary>
    public const int GenerationWord = 36;
    /// <summary>The period of a draw's reprojection tag: its surface generation (its record's generation plus its entry's)
    /// modulo this, plus one, so the tag fits the history surface's nine generation bits (<c>SdfHistoryGenMask</c>, which
    /// is at least this). Each change of either generation steps the sum by one (a change of entry index included, which
    /// the record's step aligns), so a tag repeats only after this many changes of one draw's surface.</summary>
    public const uint SurfaceTagPeriod = 511u;
    /// <summary>The first of the bound words (<see cref="BoundWords"/>). A skinned draw (<see cref="SkinBoundFlag"/>)
    /// holds its placed world bound there: center, then three half axes, then its stretch. Any other holds the growth its
    /// deformation adds to its look's object box: <see cref="GrowWord"/>'s uniform growth, then a box it is joined with
    /// (<see cref="JoinLowWord"/>, <see cref="JoinHighWord"/>); its bend's distance (<see cref="BendWord"/> + 2) grows the
    /// box along X and Z after both.</summary>
    public const int BoundWord = 37;
    /// <summary>The bound words.</summary>
    public const int BoundWords = 13;
    /// <summary>The uniform growth a sheet's displacement adds to the box (its reach), as a float.</summary>
    public const int GrowWord = BoundWord;
    /// <summary>The first of three floats: the least corner of the box the grown box is joined with (a height field's
    /// drawn height span along Y, positive infinity along an axis it leaves alone).</summary>
    public const int JoinLowWord = (BoundWord + 1);
    /// <summary>The first of three floats: the greatest corner of the joined box, negative infinity along an axis it
    /// leaves alone.</summary>
    public const int JoinHighWord = (BoundWord + 4);
    /// <summary>The selection flag of a draw no host box bounds, which every pass draws: a skinned draw whose tables could
    /// not bound it.</summary>
    public const uint UnboxedFlag = 1u;
    /// <summary>The selection flag of a glass draw (<c>SdfMeshDraw.Glass</c>).</summary>
    public const uint GlassFlag = 2u;
    /// <summary>The selection flag of a draw whose placement keeps its mesh's winding and that no plane clips: with an
    /// enclosing look (<see cref="EntryEnclosesFlag"/>), its faces say where a ray enters and leaves a solid
    /// (<c>SdfMeshDraw.EnclosesSolid</c>).</summary>
    public const uint WindingFlag = 4u;
    /// <summary>The selection flag for a draw outside the static scene (<c>SdfMeshDraw.IsStatic</c>): one that
    /// moves or animates, or glass. A pass drawing static casters alone (the distant shadow map) rejects it.</summary>
    public const uint DynamicFlag = 16u;
    /// <summary>The selection flag of a draw riding its frame slot, whose box every reader places from the slot's row as
    /// its vertices are (<c>sdfSelectionBox</c>, <c>SdfMeshBox.Ridden</c>).</summary>
    public const uint SlotBoxFlag = 32u;
    /// <summary>The selection flag for a draw that casts no shadow (<c>SdfMeshDraw.CastsNoShadow</c>): every shadow
    /// drawing (each cascade's layers, the distant map, the glass extinction) leaves it out, so a body standing between
    /// the surfaces and its own light (a star's ball, a lamp's bulb) shadows nothing.</summary>
    public const uint NoShadowFlag = 64u;
    /// <summary>The selection flag for a preview draw (<c>SdfMeshDraw.Preview</c>): the mesh raster discards it in every
    /// view whose preview range (<c>SdfWorldPackage.Preview</c>) does not hold its frame slot.</summary>
    public const uint PreviewFlag = 128u;
    /// <summary>The bit of the selection flags word the draw's audience tag starts at (<see cref="SdfMeshAudience"/>,
    /// eight bits): the views that may select the draw.</summary>
    public const int AudienceShift = 8;
    /// <summary>The selection flag of a skinned draw, whose bound words hold its placed world bound.</summary>
    public const uint SkinBoundFlag = (1u << 16);
    /// <summary>The row belongs exclusively to a settled product view of this world.</summary>
    public const uint FarOverlayFlag = (1u << 17);
    /// <summary>A raster vertex needs just the fixed affine placement in its record. There is no
    /// slot, deformation, thinning, portal transform or clipping plane to apply.</summary>
    public const uint AffineOnlyFlag = (1u << 18);
    /// <summary>The object key bit a bake group's key carries and a placed copy's never does: the keys split the range in
    /// two halves (<c>SdfMeshDresser</c>), so a kernel tells a rigid copy's draw from a group's by its key alone.</summary>
    public const uint GroupObjectKeyBit = ((ObjectKeyMask >> 1) + 1u);
    /// <summary>The bit of <see cref="FlagsWord"/> the draw's object key starts at (<c>SdfMeshDraw.ObjectKey</c>): what a
    /// view's edge search compares to find where two objects meet, the same for every draw of one object, a chunk of its
    /// mesh included, so the search can see no draw.</summary>
    public const int ObjectKeyShift = 8;
    /// <summary>The object key's largest value: the bits a visibility record keeps of it
    /// (<see cref="SdfVisibility.ObjectKeyBits"/>), which the flags word holds above <see cref="ObjectKeyShift"/>.</summary>
    public const uint ObjectKeyMask = ((1u << SdfVisibility.ObjectKeyBits) - 1u);
    /// <summary>The flag selecting world-space material coordinates independently of the geometry root slot.</summary>
    public const uint WorldMaterialFlag = 8u;
    /// <summary>The flag a record carries when its draw is clipped by a plane (a nonzero <see cref="ClipPlaneWord"/>),
    /// so a reader that only asks whether a point lies beside the cut reads the plane for such a draw alone.</summary>
    public const uint ClipFlag = 16u;
    /// <summary>The flag selecting flow deformation for the whole draw.</summary>
    public const uint BendFlag = 32u;
    /// <summary>The flag of a draw a view thins by its distance (<see cref="ThinWord"/>): each view draws it at the share
    /// of its size its rank keeps there, and none where that share is zero.</summary>
    public const uint ThinFlag = 64u;

    /// <summary>The words of one look entry.</summary>
    public const int EntryWords = 24;
    /// <summary>The entry word the mesh's first index sits at.</summary>
    public const int EntryIndexWord = 0;
    /// <summary>The entry word holding the mesh's index count.</summary>
    public const int EntryIndexCountWord = 1;
    /// <summary>The entry word the mesh's vertex section starts at: its grid's header (<see cref="SdfMeshVertexGrid"/>),
    /// then its vertices.</summary>
    public const int EntryVertexWord = 2;
    /// <summary>The entry word the mesh's first triangle material sits at.</summary>
    public const int EntryTriangleMaterialWord = 3;
    /// <summary>The entry word the mesh's members sit at.</summary>
    public const int EntrySkinWord = 4;
    /// <summary>The first of two entry words: the absolute word of the mesh's shared level table, then its coarser level
    /// count. Each level, zero included, stores its first triangle, vertex count and error as three words, and the mesh's
    /// cluster table follows the last (<see cref="ClusterHeaderWords"/>).</summary>
    public const int EntryLevelTableWord = 5;
    /// <summary>The entry's flags: the mesh's attributes (<see cref="NormalsFlag"/>, <see cref="MaterialsFlag"/>,
    /// <see cref="SkinFlag"/>, <see cref="EntryEnclosesFlag"/>) and the entry's state (<see cref="EntryShowsFlag"/>,
    /// <see cref="EntryEmptyFlag"/>).</summary>
    public const int EntryFlagsWord = 7;
    /// <summary>The entry word holding the look's material, as a signed integer, which a record's
    /// <see cref="MaterialWord"/> offsets and a mesh's triangle materials add to.</summary>
    public const int EntryMaterialWord = 8;
    /// <summary>The entry's generation: its index's count, held while it shows a mesh (zero otherwise), stepped by one
    /// whenever the surface it shows starts anew (another mesh, a return from absent or empty, a new entry at the index)
    /// and never by an address-only move of its mesh; an index keeps its count across its occupants.</summary>
    public const int EntryGenerationWord = 9;
    /// <summary>The first of three floats: the least corner of the piece's mesh's positions, in object space.</summary>
    public const int EntryLowWord = 10;
    /// <summary>The first of three floats: the greatest corner of the piece's mesh's positions.</summary>
    public const int EntryHighWord = 13;
    /// <summary>The first of the detail band's words (<c>SdfMeshBand</c>): the sphere's object-space center and radius as
    /// floats, the pixel the group's floor stands at as a float (positive for a fine slot, negative for a floor, zero for
    /// a slot every pass draws), then, for a fine slot, the first entry of the look's floor and how many entries the
    /// floor takes.</summary>
    public const int EntryBandWord = 16;
    /// <summary>The words of the detail band (<see cref="EntryBandWord"/>).</summary>
    public const int BandWords = 7;
    /// <summary>The entry flag of a mesh whose triangles enclose solids (<c>SdfMesh.Encloses</c>).</summary>
    public const uint EntryEnclosesFlag = 8u;
    /// <summary>The entry flag of an entry that shows its mesh, which stands in the mesh region: the one flag a reader
    /// draws by, so an entry of zero words (absent, unwritten, or read past the table) draws nothing. An entry whose look
    /// names a mesh that does not stand holds neither this flag nor <see cref="EntryEmptyFlag"/>: it is absent, and its
    /// other words are zero.</summary>
    public const uint EntryShowsFlag = 16u;
    /// <summary>The entry flag of a slot past its look's pieces: it draws nothing and counts as neither drawn nor
    /// absent.</summary>
    public const uint EntryEmptyFlag = 32u;
    /// <summary>The flag an entry carries when its mesh has a normal a vertex.</summary>
    public const uint NormalsFlag = 1u;
    /// <summary>The flag an entry carries when its mesh has a palette entry a triangle.</summary>
    public const uint MaterialsFlag = 2u;
    /// <summary>The flag an entry carries when its mesh has a member a vertex.</summary>
    public const uint SkinFlag = 4u;

    /// <summary>The words of a mesh's cluster table header, after its level table: the clusters it is drawn in inside its
    /// draw (zero for a mesh drawn whole), then the levels they draw apart, level zero included. Each cluster's box
    /// follows (<see cref="ClusterBoxWords"/>), then each clustered level's runs, cluster by cluster
    /// (<see cref="ClusterRunWords"/>).</summary>
    public const int ClusterHeaderWords = 2;
    /// <summary>The words of one cluster's box: its object-space center, then its half extent, as floats.</summary>
    public const int ClusterBoxWords = 6;
    /// <summary>The words of one cluster's run at one level: its first triangle among the mesh's levelled triangles, then
    /// its triangle count.</summary>
    public const int ClusterRunWords = 2;
    /// <summary>The most clusters one mesh is drawn in: one bit each of a draw's selection state.</summary>
    public const int MostClusters = 16;
    /// <summary>The most levels clusters draw apart, level zero included: two bits each of a draw's selection state.</summary>
    public const int MostClusterLevels = 4;
    /// <summary>The words of one vertex: its position's codes on its mesh's grid and its normal's octahedral word
    /// (<see cref="SdfMeshVertexGrid"/>).</summary>
    public const int VertexWords = 3;
    /// <summary>The words of one member in a mesh's members: its slot offset, its position and its orientation.</summary>
    public const int MemberWords = 8;
    /// <summary>The words of one skinned vertex: first member, second member and share, and three half gradients with padding.</summary>
    public const int SkinVertexWords = 4;
}
