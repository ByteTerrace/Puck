using System.IO.Hashing;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// What a world shows of itself to a far viewer: its settled static scene, each mesh at the coarsest level it carries,
/// placed in the world and gathered into the product's own cells (<see cref="SdfMeshCluster"/>), so its triangles are
/// bounded by the surface's area over the cell squared, then chunked and levelled (<see cref="SdfMeshChunks.Bake"/>),
/// with the materials its triangles shade with. A view that shows a world from far
/// away draws this product instead of a residency of the whole world, so it bakes nothing, holds none of the world's
/// bodies, creations or screens, and holds only the product's triangles.
/// <para>It is a derived product, a cache: named by a digest of what it is derived from (<see cref="Key"/>), kept in
/// the mesh library's store under that name, and derived only when the store holds none (<see cref="Build"/>, which
/// counts which it did in <see cref="Derived"/>). Dynamic content (a moving body or copy, a skinned or displaced mesh,
/// glass, a draw one audience alone is shown) is absent: a far viewer sees the world's ground and standing masses, never
/// its motion. So is everything incidental to the world (<see cref="SdfMeshInstance.Incidental"/>,
/// <see cref="SdfMeshDraw.Incidental"/>, <see cref="SdfFrame.IncidentalInstances"/>): a copy streamed around the world's
/// own viewers (scatter), which exists only within its stream's reach of a view, which a far viewer stands beyond; and a
/// neighbour's geometry projected across a seam, which is the neighbour's own and is shown by the neighbour's
/// product.</para>
/// <para>The name is the world's plan, computed before anything is baked. A frame's program is planned into its bake
/// groups (<see cref="SdfMeshBakeGroup.Plan{T}"/>) at the options' far distance, the world's own rather than any
/// viewer's. Each opaque, undisplaced group (<see cref="Places"/>) is named by its shape and material ids
/// (<see cref="SdfMeshBakeGroup.Shape"/>, <see cref="SdfMeshBakeGroup.MaterialOrder"/>), which no tier changes, at every
/// placement the dresser draws it at standing still: a static group once where it stands, or at each static copy of the
/// template it belongs to; a dynamic slot at each static copy that places it; a copy adding its material offset. Each
/// static authored mesh (a host draw, or a copy's own mesh) is named by its positions. So a stored product is found from a frame alone (<see cref="Take"/> without a bake, then
/// <see cref="Read"/>), with no bake, no far tier and no residency of the world it shows.</para>
/// <para>The contract with the bake, on a miss: the residency the product is derived from holds
/// <see cref="SdfMeshPathBake.FarDemand"/>, which demands every group the product reads at its far tier at least
/// (<see cref="SdfMeshTier.Far"/>), and the product is taken at CPU readiness (<see cref="SdfMeshPathBake.FarReadiness"/>);
/// nothing finer is owed for it. <see cref="Take"/> with the bake hands the derivation each group's drawn mesh by the
/// group's selector (<see cref="SdfMeshPathBake.DescribeFarMeshes"/>), and the derivation places that mesh's coarsest level
/// at the plan's placements. A product derived at the far tier serves a residency standing at any finer one, since the
/// tiers differ by less than the product's cell.</para>
/// <para>Invariant: a product's name is a function of its world's document and the options alone, never of a viewer.
/// Enforced in <see cref="Take"/>, the one door every name is made through: it plans at the options' far distance, and
/// keeps nothing a viewer or a neighbour decides (an incidental copy, draw or group, or one an audience alone is
/// shown).</para>
/// <para>Invariant: a product is kept only under the name of the plan its triangles were placed by. Enforced in
/// <see cref="Build"/>, the one door that derives a product: it names and derives from one <see cref="Inputs"/>' plan,
/// and <see cref="Take"/> hands a bake's meshes only where the bake's program shares the frame's field and the bake is
/// planned at the options' far distance (<see cref="SdfFrame.PlanDistance"/>), so a selector names the same group in the
/// plan and in the bake.</para>
/// <para>Invariant: every triangle of the product reads a material the product carries. Enforced in <see cref="Build"/>:
/// its materials are the ids the plan's placements carry, in ascending order, a derived triangle is numbered by its
/// id's place among them, and a triangle whose id is not among them (a screen's) is left out; a stored product was
/// derived under the same ids, which its name digests.</para>
/// </summary>
public sealed class SdfFarProduct : IDisposable {
    /// <summary>The product's cell when its options state none, in metres: the side of the cells its vertices are
    /// gathered into, and the cell its levels are measured against (<see cref="SdfMesh.BakeCell"/>).</summary>
    public const float DefaultCell = 1f;

    // What the name digests besides the plan: the product's kind, so no bake group's geometry shares a name with one.
    private static ReadOnlySpan<byte> Kind => "puck.far-product"u8;

    // The palette the product's material ids name, and those ids, from which Materials is picked when first read: the
    // derivation names materials by id and copies no material value, so no material's layout reaches the bake's code
    // identity (SdfMeshBakeClosure).
    private readonly IReadOnlyList<SdfMaterial> m_palette;
    private readonly int[] m_materialIds;
    private SdfMaterial[]? m_materials;

    private SdfFarProduct(SdfMesh mesh, IReadOnlyList<SdfMaterial> palette, int[] materialIds, UInt128 key, bool derived, int sourcePieces, long sourceTriangles) {
        Mesh = mesh;
        m_palette = palette;
        m_materialIds = materialIds;
        Key = key;
        Derived = derived;
        SourcePieces = sourcePieces;
        SourceTriangles = sourceTriangles;
    }

    /// <summary>Gets the product's mesh, in the world's coordinates, its pieces each drawn by one draw
    /// (<see cref="DrawsAt"/>). The product holds one claim on it until it is disposed.</summary>
    public SdfMesh Mesh { get; }
    /// <summary>Gets the materials the mesh's triangles name, in the order its triangle materials count them.</summary>
    public IReadOnlyList<SdfMaterial> Materials => (m_materials ??= Array.ConvertAll(array: m_materialIds, converter: id => m_palette[id]));
    /// <summary>Gets the digest of what the product is derived from: the world's plan (each read group's shape and
    /// material ids at each placement, each static authored mesh's positions at its placement) and the options. It
    /// names the product in the mesh store, on every machine and run.</summary>
    public UInt128 Key { get; }
    /// <summary>Gets whether this process derived the product (clustered and levelled it), rather than read it from the
    /// store.</summary>
    public bool Derived { get; }
    /// <summary>Gets how many placed mesh pieces the product was derived from; zero for a product read from the
    /// store.</summary>
    public int SourcePieces { get; }
    /// <summary>Gets how many triangles the source pieces' coarsest levels held before the product's own merge; zero for
    /// a product read from the store.</summary>
    public long SourceTriangles { get; }
    /// <summary>Gets the product's triangles at its finest level.</summary>
    public int Triangles => Mesh.TriangleCount;
    /// <summary>Gets the bytes the product's mesh holds.</summary>
    public long Bytes => Mesh.StorageBytes;

    /// <summary>Returns whether a far product reads a bake group where it stands: a static, opaque, undisplaced group,
    /// the groups its far demand asks (<see cref="SdfMeshPathBake.FarDemand"/>).</summary>
    /// <param name="group">The group.</param>
    /// <returns>Whether the product reads the group.</returns>
    internal static bool Reads(SdfMeshBakeGroup group) => (!group.Dynamic && Places(group: group));
    /// <summary>Returns whether a far product places a bake group's mesh wherever a static copy draws it: an opaque,
    /// undisplaced group, static (<see cref="Reads"/>) or a dynamic slot a static copy places.</summary>
    /// <param name="group">The group.</param>
    /// <returns>Whether the product places the group's mesh.</returns>
    internal static bool Places(SdfMeshBakeGroup group) => (!group.Glass && (group.Displacement is null));

    /// <summary>Returns the draws that draw the product: one per piece of its mesh, each naming that piece
    /// (<see cref="SdfMesh.Piece"/>), static, in the world's coordinates, shading with the materials from
    /// <paramref name="materialBase"/> on.</summary>
    /// <param name="materialBase">The index of the product's first material in the program that draws it.</param>
    /// <param name="identity">The draws' picking identity.</param>
    /// <returns>The draws.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="identity"/> is <see langword="null"/>.</exception>
    public SdfMeshDraw[] DrawsAt(int materialBase, object identity) {
        ArgumentNullException.ThrowIfNull(argument: identity);

        var draws = new SdfMeshDraw[Mesh.PieceCount];

        for (var piece = 0; (piece < draws.Length); piece++) {
            draws[piece] = new SdfMeshDraw(identity: identity, material: materialBase, mesh: Mesh.Piece(index: piece), objectToWorld: Matrix4x4.Identity) { Piece = piece };
        }
        return draws;
    }
    /// <summary>Describes the product as <c>world.residency</c> prints it.</summary>
    /// <returns>One line.</returns>
    public override string ToString() => $"far-product key={Key:x32} {(Derived ? $"derived source-pieces={SourcePieces} source-triangles={SourceTriangles}" : "stored")} triangles={Triangles} pieces={Mesh.PieceCount} materials={m_materialIds.Length} bytes={Bytes}";
    /// <summary>Releases the product's claim on its mesh. A draw that still names the mesh keeps it through its own
    /// rows' claims.</summary>
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) == 0) { Mesh.Release(); }
    }
    private int m_disposed;

    /// <summary>Takes what a product is named and built from out of a frame, on the thread that owns the frame: a claim on
    /// its program, its dynamic transforms and sampled set, its static templates, its static copies that every viewer is
    /// shown, its static authored draws with a claim on each mesh, its program's materials, and with a bake, each drawn
    /// mesh of a group the product reads (<see cref="SdfMeshPathBake.DescribeFarMeshes"/>), claimed.</summary>
    /// <param name="frame">The frame: a residency's dressed frame (<see cref="SdfWorldResidency.Frame"/>), or any frame
    /// composed of the world, which names the product as well.</param>
    /// <param name="options">What the product keeps, and the far distance its world is planned at.</param>
    /// <param name="bake">The bake of the residency the frame was dressed by, whose meshes a derivation places; or
    /// <see langword="null"/> for inputs that name the product and read it from the store (<see cref="Read"/>) and can
    /// derive only a product of authored meshes alone.</param>
    /// <returns>The inputs, which <see cref="Build"/> or <see cref="Read"/> consumes and releases; <see langword="null"/>
    /// when the bake does not draw the frame's program (its next frame will).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    public static Inputs? Take(SdfFrame frame, SdfFarProductOptions options, SdfMeshPathBake? bake = null) {
        ArgumentNullException.ThrowIfNull(argument: frame);
        ArgumentNullException.ThrowIfNull(argument: options);

        var program = frame.Program;

        // A bake planned at another far distance than the product's holds other groups than the plan names: a selector
        // would name one group in the plan and another in the bake.
        if ((bake is not null) && ((bake.Program is not { } baked) || !program.SharesField(other: baked) || (bake.PlanDistance != options.FarDistance))) { return null; }

        var copies = new List<CopyRow>();

        foreach (var copy in frame.MeshInstances) {
            // An incidental copy (scatter laid out around the frame's viewers, or a neighbour's projected across a seam)
            // is not the world's own document's, so the product leaves it out.
            if (!copy.IsDynamic && !copy.Incidental && (copy.Audience == SdfMeshAudience.Neutral)) {
                // A template's copy ignores its asset slot; any other places its slots, each once.
                copies.Add(item: new CopyRow(Material: copy.Material, MaterialOffset: copy.MaterialOffset, Matrix: copy.Matrix, Mesh: copy.Mesh, Template: copy.TemplateRange,
                    Slots: ((copy.TemplateRange is not null) ? [] : [.. copy.OtherAssetSlots.Prepend(element: copy.AssetSlot).Distinct()])));
            }
        }

        var authored = new List<SdfMeshDraw>();

        foreach (var draw in frame.MeshDraws) {
            if (draw.InStaticScene && !draw.Incidental) { authored.Add(item: draw); }
        }

        Dictionary<int, SdfFarShown>? shown = null;

        var claims = new SdfMeshClaims();
        try {
            var degraded = false;
            if (bake is not null) {
                shown = [];
                degraded = bake.DescribeFarMeshes(into: shown, claims: claims);
            }
            return new Inputs(authored: authored, copies: copies, frame: frame, options: options, shown: shown,
                claims: claims, degraded: degraded);
        } catch {
            claims.Dispose();
            throw;
        }
    }
    /// <summary>Reads the product its inputs name from the library's store, on a worker, deriving nothing. Releases the
    /// inputs' claims whatever happens.</summary>
    /// <param name="inputs">What <see cref="Take"/> took.</param>
    /// <param name="library">The library whose store keeps the product.</param>
    /// <param name="identity">The identity of the bake whose code derives the product
    /// (<see cref="SdfMeshBakeIdentity.Value"/>), which names the store's set.</param>
    /// <param name="product">The stored product, which the caller disposes; <see langword="null"/> when the store holds
    /// none, or holds that the product kept nothing.</param>
    /// <returns>Whether the store holds the product, empty or not; <see langword="false"/> is a miss, which only
    /// <see cref="Build"/> from a bake's inputs answers.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="inputs"/> or <paramref name="library"/> is <see langword="null"/>.</exception>
    /// <exception cref="HostMemoryRefusedException">The account had no room to read the stored product; a later call may.</exception>
    public static bool Read(Inputs inputs, SdfMeshLibrary library, UInt128 identity, out SdfFarProduct? product) {
        ArgumentNullException.ThrowIfNull(argument: inputs);
        ArgumentNullException.ThrowIfNull(argument: library);

        using (inputs) { return Stored(identity: identity, inputs: inputs, library: library, product: out product); }
    }
    /// <summary>Answers the product of its inputs, on a worker: the stored product when the library's store holds one
    /// under the inputs' name, and otherwise one derived here (each placed mesh's coarsest level placed in the world,
    /// gathered into the product's cells, chunked and levelled at the product's cell) and kept in the store under that
    /// name. Releases the inputs' claims whatever happens.</summary>
    /// <param name="inputs">What <see cref="Take"/> took.</param>
    /// <param name="library">The library whose store keeps the product and whose allocator and account hold it, or
    /// <see langword="null"/> to derive a product held in managed arrays and kept nowhere.</param>
    /// <param name="identity">The identity of the bake whose code derives the product
    /// (<see cref="SdfMeshBakeIdentity.Value"/>), which names the store's set.</param>
    /// <returns>The product, which the caller disposes, or <see langword="null"/> when no triangle survives.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="inputs"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The store holds no product of inputs taken without a bake whose plan
    /// places a bake group: they name the product but hold none of its meshes.</exception>
    /// <exception cref="HostMemoryRefusedException">The account had no room for the read or the derivation's workspace;
    /// nothing is kept, and a later call may derive it.</exception>
    public static SdfFarProduct? Build(Inputs inputs, SdfMeshLibrary? library = null, UInt128 identity = default) {
        ArgumentNullException.ThrowIfNull(argument: inputs);

        using (inputs) {
            if (!inputs.Degraded && (library is not null) && Stored(identity: identity, inputs: inputs, library: library, product: out var stored)) { return stored; }

            var plan = inputs.Plan;
            var geometry = new SdfMeshGeometry(Dynamic: false, Hash: plan.Key);
            using var owner = library?.Account.CreateOwner(allowance: MemoryAllowance.Authoring, memoryClass: MemoryClass.Workspace, name: "far-product");
            // The library takes its own claim at Store. A degraded or standalone mesh instead
            // keeps its independent planes after the clustering workspace has gone.
            using var products = library is not null && !inputs.Degraded ? new RentedScope(owner, library.Allocator) : null;
            var derived = Derive(owner, products, inputs: inputs, library: library, plan: plan, sourcePieces: out var pieces, sourceTriangles: out var sourceTriangles);

            if (derived is null) {
                if (!inputs.Degraded) { library?.StoreEmpty(geometry: geometry, identity: identity, persist: true); }
                return null;
            }
            return new SdfFarProduct(derived: true, key: plan.Key, materialIds: plan.Ids, palette: inputs.Materials, sourcePieces: pieces, sourceTriangles: sourceTriangles,
                mesh: ((library is null || inputs.Degraded) ? derived : library.Store(geometry: geometry, identity: identity, materials: MaterialPlaces(count: plan.Ids.Length), mesh: derived, workspace: owner)));
        }
    }

    // Whether the store holds the inputs' product, and the product read when it holds one with triangles.
    private static bool Stored(Inputs inputs, SdfMeshLibrary library, UInt128 identity, out SdfFarProduct? product) {
        var plan = inputs.Plan;
        var geometry = new SdfMeshGeometry(Dynamic: false, Hash: plan.Key);

        product = null;
        if (!library.Holds(geometry: geometry, identity: identity)) { return false; }
        if (library.TryLoad(declined: out var declined, geometry: geometry, identity: identity, materials: MaterialPlaces(count: plan.Ids.Length), mesh: out var mesh, refusal: out _)) {
            product = ((mesh is null) ? null : new SdfFarProduct(derived: false, key: plan.Key, materialIds: plan.Ids, mesh: mesh, palette: inputs.Materials, sourcePieces: 0, sourceTriangles: 0L));
            return true;
        }
        // A stored product the account has no room to read is never derived instead: deriving it needs more.
        if (declined) { throw new HostMemoryRefusedException(bytes: 0L, owner: "far-product"); }
        return false;
    }
    // The product's triangles count its own materials, so the store's material places are its indices.
    private static int[] MaterialPlaces(int count) {
        var places = new int[count];

        for (var place = 0; (place < count); place++) { places[place] = place; }
        return places;
    }

    // The plan the product is named and derived by: the groups the product reads among the program's planned groups, the
    // placements each is drawn at, each static authored mesh piece at its placement, and the name and material ids those
    // digest. Each placement adds one element to an unordered digest, since copies and draws come in no fixed order: its
    // source's name (a group's shape, or an authored piece's positions), the material ids it carries, its placement and its
    // material base.
    private static Planned PlanOf(Inputs inputs) {
        var groups = SdfMeshBakeGroup.Plan(
            create: static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            farDistance: inputs.Options.FarDistance,
            program: inputs.Program,
            sampled: inputs.Sampled,
            transforms: inputs.Transforms
        );
        // Where the dresser draws a group (SdfMeshPathBake.CopiesOf): a static template's instances only at the copies that
        // name the template, none where nothing copies it; a dynamic slot at the copies that place it, of which the static
        // ones are kept here; any other static group where it stands.
        var templateOf = new Dictionary<int, SdfMeshTemplateRange>();
        var templateCopies = new Dictionary<SdfMeshTemplateRange, List<CopyRow>>();
        var slotCopies = new Dictionary<int, List<CopyRow>>();
        var placements = new List<GroupPlacement>();

        foreach (var range in inputs.Templates) {
            for (var instance = range.FirstInstance; (instance < (range.FirstInstance + range.InstanceCount)); instance++) { templateOf[instance] = range; }
        }
        foreach (var copy in inputs.Copies) {
            if (copy.Template is { } range) { Index(table: templateCopies, key: range, copy: copy); }
            foreach (var slot in copy.Slots) { Index(table: slotCopies, key: slot, copy: copy); }
        }
        foreach (var group in groups) {
            if (!Places(group: group)) { continue; }

            List<CopyRow>? copies;

            if (group.Dynamic) {
                _ = slotCopies.TryGetValue(key: group.Slot, value: out copies);
            } else if (IncidentalHolds(instance: group.FirstInstance)) {
                // A static group an incidental emitter declared (a neighbour's row across a seam) is not the world's own.
                continue;
            } else if (templateOf.TryGetValue(key: group.FirstInstance, value: out var range)) {
                _ = templateCopies.TryGetValue(key: range, value: out copies);
            } else {
                placements.Add(item: new GroupPlacement(Group: group, Offset: 0, Placement: Matrix4x4.Identity));
                continue;
            }
            foreach (var copy in (copies ?? [])) { placements.Add(item: new GroupPlacement(Group: group, Offset: copy.MaterialOffset, Placement: copy.Matrix)); }
        }

        var count = inputs.MaterialCount;
        var ids = new SortedSet<int>();
        var digest = MultisetDigest.Empty;
        var element = new XxHash3();
        var counted = 0;

        foreach (var placed in placements) {
            var group = placed.Group;

            element.Reset();
            foreach (var id in group.MaterialOrder) { Carry(id: (placed.Offset + id)); }
            Add(materials: MemoryMarshal.AsBytes(span: group.MaterialOrder.AsSpan()), material: placed.Offset, name: group.Shape, placement: placed.Placement);
        }
        foreach (var piece in inputs.Authored) {
            using var held = piece.Mesh.Hold();

            if (!held.Readable) { continue; }

            var pieceMaterials = held.TriangleMaterials.Span;

            element.Reset();
            if (pieceMaterials.IsEmpty) { Carry(id: piece.Material); }
            foreach (var carried in pieceMaterials) { Carry(id: (piece.Material + ((int)carried))); }
            Add(materials: MemoryMarshal.AsBytes(span: pieceMaterials), material: piece.Material, placement: piece.Placement,
                name: XxHash128.HashToUInt128(source: MemoryMarshal.AsBytes(span: held.Positions.Span), seed: piece.Mesh.TriangleCount));
        }

        var kept = new int[ids.Count];

        ids.CopyTo(array: kept);

        var whole = new XxHash128();
        var cell = inputs.Options.Cell;
        var minimum = inputs.Options.MinimumSize;
        var far = inputs.Options.FarDistance;
        var value = digest.Value;

        whole.Append(source: Kind);
        whole.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in cell)));
        whole.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in minimum)));
        whole.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in far)));
        whole.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<ulong>(reference: in value)));
        whole.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in counted)));
        whole.Append(source: MemoryMarshal.AsBytes(span: kept.AsSpan()));
        return new Planned(Ids: kept, Key: whole.GetCurrentHashAsUInt128(), Placements: placements);

        // An id the program does not hold (a screen's face) has nothing to shade with in the product.
        void Carry(int id) {
            if ((id >= 0) && (id < count)) { _ = ids.Add(item: id); }
        }
        bool IncidentalHolds(int instance) {
            foreach (var span in inputs.Incidental) {
                if (span.Holds(instance: instance)) { return true; }
            }
            return false;
        }
        static void Index<TKey>(Dictionary<TKey, List<CopyRow>> table, TKey key, CopyRow copy) where TKey : notnull {
            if (!table.TryGetValue(key: key, value: out var list)) { table.Add(key: key, value: list = []); }
            list.Add(item: copy);
        }
        void Add(UInt128 name, ReadOnlySpan<byte> materials, Matrix4x4 placement, int material) {
            element.Append(source: materials);
            element.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<UInt128>(reference: in name)));
            element.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<Matrix4x4>(reference: in placement)));
            element.Append(source: MemoryMarshal.AsBytes(span: new ReadOnlySpan<int>(reference: in material)));
            digest = digest.Add(element: element.GetCurrentHashAsUInt64());
            counted++;
        }
    }
    // Derives the product's mesh: the cluster of every placed piece's coarsest level, chunked and levelled, its workspace
    // native and charged to one owner in the library's account, so a refusal ends the derivation with nothing held. A
    // placed group draws the mesh its bake draws for it; one the bake draws nothing for (no surface, or none landed) adds
    // nothing.
    private static SdfMesh? Derive(IAllocationObserver? owner, RentedScope? products, Inputs inputs, Planned plan, SdfMeshLibrary? library, out int sourcePieces, out long sourceTriangles) {
        var options = inputs.Options;
        var ids = plan.Ids;
        using var cluster = new SdfMeshCluster(allocator: library?.Allocator, cell: options.Cell, owner: owner);
        using var remap = new OwnedBuffer<int>(library?.Allocator, owner);
        var pieces = 0;
        var triangles = 0L;

        foreach (var placed in plan.Placements) {
            var shown = (inputs.Shown ?? throw new InvalidOperationException(message: "Inputs taken without a bake name a far product but hold none of its groups' meshes."));

            if (!shown.TryGetValue(key: placed.Group.Selector, value: out var drawn)) { continue; }
            for (var piece = 0; (piece < drawn.Mesh.PieceCount); piece++) {
                Place(material: (placed.Offset + drawn.Shift), piece: drawn.Mesh.Piece(index: piece), placement: placed.Placement);
            }
        }
        foreach (var piece in inputs.Authored) { Place(material: piece.Material, piece: piece.Mesh, placement: piece.Placement); }
        sourcePieces = pieces;
        sourceTriangles = triangles;
        return ((cluster.TriangleCount == 0) ? null : SdfMeshChunks.Bake(allocator: library?.Allocator, mesh: cluster.Build(products), owner: owner));

        // Adds one placed piece's coarsest level, its triangles' ids each the material base plus the id they carry.
        void Place(SdfMesh piece, Matrix4x4 placement, int material) {
            // A skinned mesh reads its members' live slots, so it never stands still (SdfMeshDraw.IsStatic).
            if (!piece.VertexMembers.IsEmpty) { return; }

            using var held = piece.Hold();

            if (!held.Readable) { return; }

            var level = piece.Levels.Count;
            var pieceIndices = held.LevelIndices(level: level).Span;
            var pieceMaterials = held.LevelMaterials(level: level).Span;
            var piecePositions = held.Positions.Span;
            var pieceNormals = held.Normals.Span;

            if (pieceIndices.IsEmpty) { return; }
            if (!SpansAtLeast(indices: pieceIndices, placement: in placement, positions: piecePositions, size: options.MinimumSize)) { return; }

            pieces++;
            triangles += (pieceIndices.Length / 3);
            if (remap.Length < piecePositions.Length) { remap.Resize(piecePositions.Length, clear: false, preserve: false); }
            remap.AsSpan(start: 0, length: piecePositions.Length).Fill(value: -1);

            for (var corner = 0; (corner < pieceIndices.Length); corner += 3) {
                var place = Array.BinarySearch(array: ids, value: (material + (pieceMaterials.IsEmpty ? 0 : ((int)pieceMaterials[(corner / 3)]))));

                // A triangle whose material the product does not carry (a screen's face) has nothing to shade with here.
                if (place < 0) { continue; }

                int a, b, c;

                if (pieceNormals.IsEmpty) {
                    // A mesh without normals (an authored sheet) takes its face's normal at each corner.
                    var pa = Vector3.Transform(position: piecePositions[((int)pieceIndices[corner])], matrix: placement);
                    var pb = Vector3.Transform(position: piecePositions[((int)pieceIndices[(corner + 1)])], matrix: placement);
                    var pc = Vector3.Transform(position: piecePositions[((int)pieceIndices[(corner + 2)])], matrix: placement);
                    var face = SdfMeshAudit.FaceNormal(a: pa, b: pb, c: pc);

                    if (face == Vector3.Zero) { continue; }
                    (a, b, c) = (cluster.Add(normal: face, position: pa), cluster.Add(normal: face, position: pb), cluster.Add(normal: face, position: pc));
                } else {
                    a = ClusterOf(cluster: cluster, normals: pieceNormals, placement: in placement, positions: piecePositions, remap: remap, vertex: ((int)pieceIndices[corner]));
                    b = ClusterOf(cluster: cluster, normals: pieceNormals, placement: in placement, positions: piecePositions, remap: remap, vertex: ((int)pieceIndices[(corner + 1)]));
                    c = ClusterOf(cluster: cluster, normals: pieceNormals, placement: in placement, positions: piecePositions, remap: remap, vertex: ((int)pieceIndices[(corner + 2)]));
                }
                cluster.AddTriangle(a: a, b: b, c: c, material: ((uint)place));
            }
        }
    }

    // Whether the triangles' world-space box reaches the size on its longest side: a smaller part is below what a far
    // viewer resolves, and the product leaves it out.
    private static bool SpansAtLeast(ReadOnlySpan<uint> indices, in Matrix4x4 placement, ReadOnlySpan<Vector3> positions, float size) {
        if (!(size > 0f)) { return true; }

        var low = new Vector3(value: float.PositiveInfinity);
        var high = new Vector3(value: float.NegativeInfinity);

        foreach (var index in indices) {
            var point = Vector3.Transform(position: positions[((int)index)], matrix: placement);

            low = Vector3.Min(value1: low, value2: point);
            high = Vector3.Max(value1: high, value2: point);
        }
        return (VectorFunctions.MaxComponent(value: (high - low)) >= size);
    }
    // The cluster a piece's vertex joins, placed in the world: each vertex joins once, however many triangles name it.
    private static int ClusterOf(SdfMeshCluster cluster, Span<int> remap, int vertex, ReadOnlySpan<Vector3> positions, ReadOnlySpan<Vector3> normals, in Matrix4x4 placement) {
        if (remap[vertex] < 0) {
            remap[vertex] = cluster.Add(
                normal: Normalized(normal: Vector3.TransformNormal(normal: normals[vertex], matrix: placement)),
                position: Vector3.Transform(position: positions[vertex], matrix: placement));
        }
        return remap[vertex];
    }
    private static Vector3 Normalized(Vector3 normal) {
        var length = normal.Length();

        return ((length > 0f) ? (normal / length) : Vector3.UnitY);
    }

    // A static copy every viewer is shown, as the frame held it: of a template, or of its own authored mesh.
    // Slots holds the dynamic slots the copy places (its asset slot and its others), none for a template's copy.
    internal readonly record struct CopyRow(SdfMeshTemplateRange? Template, int[] Slots, Matrix4x4 Matrix, int MaterialOffset, SdfMesh? Mesh, int Material);
    // A static authored mesh piece at its placement, with the material its triangles' ids are added to.
    internal readonly record struct AuthoredPiece(SdfMesh Mesh, Matrix4x4 Placement, int Material);
    // A group the product reads at one placement, with the offset a copy adds to its material ids.
    internal readonly record struct GroupPlacement(SdfMeshBakeGroup Group, Matrix4x4 Placement, int Offset);
    internal sealed record Planned(UInt128 Key, int[] Ids, List<GroupPlacement> Placements);

    /// <summary>What a product is named and built from: a frame's program, held by a claim, with its dynamic transforms,
    /// sampled set and static templates; its static copies; its static authored mesh pieces, each claimed; the program's
    /// materials; and with a bake, each drawn mesh of a group the product reads, claimed. Its plan, which names the
    /// product, is made on the first read, on the worker that reads or builds it. Only <see cref="Take"/> makes one.</summary>
    public sealed class Inputs : IDisposable {
        private readonly SdfMeshClaims m_claims;
        private SdfProgram? m_program;
        private Planned? m_plan;

        internal Inputs(SdfFrame frame, SdfFarProductOptions options, List<CopyRow> copies, List<SdfMeshDraw> authored, Dictionary<int, SdfFarShown>? shown, SdfMeshClaims claims, bool degraded) {
            m_claims = claims;
            Degraded = degraded;
            var program = frame.Program;

            SdfProgram.Exchange(held: ref m_program, next: program);
            Transforms = [.. frame.DynamicTransforms];
            Sampled = frame.Sampled.Baked;
            Templates = [.. frame.MeshTemplateRanges];
            Incidental = [.. frame.IncidentalInstances];
            Copies = copies;
            Materials = program.Appearance.Materials;
            MaterialCount = Materials.Count;
            Options = options;
            Shown = shown;
            try {
                foreach (var draw in authored) {
                    var piece = draw.Mesh.Piece(index: draw.Piece);

                    m_claims.Claim(mesh: piece);
                    Authored.Add(item: new AuthoredPiece(Material: draw.Material, Mesh: piece, Placement: draw.FixedPlacement));
                }
                foreach (var copy in copies) {
                    if (copy.Mesh is not { } mesh) { continue; }
                    for (var piece = 0; (piece < mesh.PieceCount); piece++) {
                        m_claims.Claim(mesh: mesh.Piece(index: piece));
                        Authored.Add(item: new AuthoredPiece(Material: (copy.Material + copy.MaterialOffset), Mesh: mesh.Piece(index: piece), Placement: copy.Matrix));
                    }
                }
            } catch {
                Dispose();
                throw;
            }
        }

        internal SdfProgram Program => (m_program ?? throw new ObjectDisposedException(objectName: nameof(Inputs)));
        internal DynamicTransform[] Transforms { get; }
        internal SdfSampledSet Sampled { get; }
        internal SdfMeshTemplateRange[] Templates { get; }
        // The program's instances an incidental emitter declared, whose static groups the plan leaves out.
        internal SdfInstanceSpan[] Incidental { get; }
        internal List<CopyRow> Copies { get; }
        internal List<AuthoredPiece> Authored { get; } = [];
        // The palette, which the derivation hands on to the product and never reads: a read of a material value, or a call
        // on the list, would put the material's layout in the bake's code identity (SdfMeshBakeClosure). Its count is read
        // apart for the same reason.
        internal IReadOnlyList<SdfMaterial> Materials { get; }
        internal int MaterialCount { get; }
        internal SdfFarProductOptions Options { get; }
        // Each read group's drawn mesh by the group's selector, null for inputs taken without a bake.
        internal Dictionary<int, SdfFarShown>? Shown { get; }
        internal bool Degraded { get; }
        // The plan, made once on the thread that first reads it while the program's claim stands.
        internal Planned Plan => (m_plan ??= PlanOf(inputs: this));

        /// <summary>Gets the key the inputs name the product by (<see cref="Key"/>), planning the program on the first
        /// read.</summary>
        public UInt128 Key => Plan.Key;

        /// <summary>Releases the claims on the inputs' program and meshes.</summary>
        public void Dispose() {
            m_claims.Dispose();
            SdfProgram.Exchange(held: ref m_program, next: null);
        }
    }
}
/// <summary>The mesh a bake draws for a group a far product reads, whatever tier it was baked at, and the offset its
/// draws add to the ids its triangles carry to name the group's own, as the dresser's draws of it add.</summary>
/// <param name="Mesh">The drawn mesh.</param>
/// <param name="Shift">The offset onto the group's material order.</param>
internal readonly record struct SdfFarShown(SdfMesh Mesh, int Shift);
/// <summary>What a world's far product keeps (<see cref="SdfFarProduct"/>).</summary>
/// <param name="Cell">The side, in metres, of the cells the product gathers its vertices into, and the cell its levels are
/// measured against: its coarser levels stay within multiples of it (<see cref="SdfMeshCollapse.CellShares"/>), which the
/// far view's draws choose between by the pixels they cover. Positive.</param>
/// <param name="MinimumSize">The least size, in metres, a static piece's longest side reaches to enter the product: a far
/// viewer resolves nothing smaller. Zero keeps every static piece.</param>
/// <param name="FarDistance">The far distance, in metres, the product's world is planned at
/// (<see cref="SdfMeshBakeGroup.Plan{T}"/>): the world's own, never a viewer's, so every frame of the world names one
/// product whichever residency or view composed it, and a residency that derives it plans its bake at the same distance
/// (<see cref="SdfFrame.PlanDistance"/>). Positive.</param>
/// <remarks>A class, so <c>new SdfFarProductOptions()</c> takes the defaults above: a struct's parameterless
/// <c>new</c> is its zero value, a cell of zero metres, which no product can be gathered into.</remarks>
public sealed record SdfFarProductOptions(float Cell = SdfFarProduct.DefaultCell, float MinimumSize = 0f, float FarDistance = SdfFrame.DefaultFarDistance);
