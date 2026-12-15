using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>
/// The scene a far view of a world composes: that world's far product (<see cref="SdfFarProduct"/>) and nothing else. It
/// emits the product's materials and no shape, so the residency that draws it plans no bake group and bakes nothing,
/// and it publishes one static draw per piece of the product's mesh. A product never changes under its emitter: a world
/// whose product is built again gets a new emitter, and so a new scene, which keeps every program this emitter's frames
/// carry holding the materials its draws name.
/// </summary>
public sealed class WorldFarProductEmitter : ISdfSceneEmitter {
    private SdfMeshDraw[] m_draws = [];
    private int m_materialBase = -1;

    /// <summary>Initializes a new instance of the <see cref="WorldFarProductEmitter"/> class.</summary>
    /// <param name="product">The product the scene draws.</param>
    /// <exception cref="ArgumentNullException"><paramref name="product"/> is <see langword="null"/>.</exception>
    public WorldFarProductEmitter(SdfFarProduct product) {
        ArgumentNullException.ThrowIfNull(argument: product);
        Product = product;
    }

    /// <summary>Gets the product the scene draws.</summary>
    public SdfFarProduct Product { get; }
    /// <inheritdoc/>
    public IReadOnlyList<SdfMeshDraw> MeshDraws => m_draws;
    /// <inheritdoc/>
    public long MeshDrawsRevision { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Adds the product's materials. The draws' material base is the builder's material count before them, the
    /// same on every emission of one composition, so the draws are made at the first emission and kept.</remarks>
    public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) {
        ArgumentNullException.ThrowIfNull(argument: builder);

        var materialBase = AddPalette(builder, Product);
        if (materialBase != m_materialBase) {
            m_materialBase = materialBase;
            m_draws = Product.DrawsAt(identity: this, materialBase: materialBase);
            MeshDrawsRevision++;
        }
    }

    internal static int AddPalette(SdfProgramBuilder builder, SdfFarProduct product) {
        var materialBase = builder.MaterialCount;
        foreach (var material in product.Materials) { _ = builder.AddMaterial(material); }
        return materialBase;
    }
}

// The last segment of a routed scene. Append the product once for all its readers. Emission may run before the
// new program lands, so its draws enter the frame only once the composition holds the matching material table.
internal sealed class WorldFarOverlay : ISdfSceneEmitter, IDisposable {
    private SdfMeshDraw[] m_draws = [];
    private int m_revision;

    internal SdfCompositionFrameSource? Source { get; set; }
    internal SdfFarProduct? Product { get; private set; }

    internal void Set(SdfFarProduct? product) {
        if (ReferenceEquals(Product, product)) { return; }
        _ = product?.Mesh.Acquire();
        Product?.Mesh.Release();
        Product = product;
        m_draws = [];
        m_revision++;
        MeshDrawsRevision++;
    }

    public int RevisionComponentCount => 1;
    public void WriteRevision(Span<int> destination) => destination[0] = m_revision;
    public IReadOnlyList<SdfMeshDraw> MeshDraws => Source is { Building: false } ? m_draws : [];
    public long MeshDrawsRevision { get; private set; }
    public void Emit(SdfProgramBuilder builder, in SdfEmitContext context) {
        if (Product is not { } product) { return; }
        var materialBase = WorldFarProductEmitter.AddPalette(builder, product);
        m_draws = product.DrawsAt(materialBase, product);
        for (var piece = 0; piece < m_draws.Length; piece++) {
            m_draws[piece] = m_draws[piece] with { FarOverlay = true, Incidental = true, CastsNoShadow = true };
        }
        MeshDrawsRevision++;
    }

    public void Dispose() => Set(null);
}
