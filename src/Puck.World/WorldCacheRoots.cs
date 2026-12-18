namespace Puck.World;

/// <summary>
/// The device caches a boot reads and fills: the compiled worlds it derives, the <c>.puck</c> compiles its sources
/// produce, the meshes its presentation bakes, the shader bytecode its compiler produces, and the pipelines its device's
/// driver compiles. Each holds a pure function of its inputs and the build, never of
/// a run's state, so they live outside the state root and every boot that names the same directories shares them. The
/// desktop World's entry point names the per-user directories (<see cref="Puck.Abstractions.PuckUserDirectory"/>) and
/// nothing else does; the boot registers the roots it was handed and every consumer takes them from there, so a host
/// or test fixture that composes World services carries directories of its own. Immutable.
/// </summary>
public sealed class WorldCacheRoots {
    /// <summary>Initializes a new instance of the <see cref="WorldCacheRoots"/> class. Nothing is created until a
    /// cache writes.</summary>
    /// <param name="compiledWorlds">The directory derived compiled worlds are written to, made absolute here.</param>
    /// <param name="compilations">The directory held <c>.puck</c> compiles persist in, made absolute here.</param>
    /// <param name="meshes">The directory the baked-mesh store keeps its entries in, made absolute here.</param>
    /// <param name="pipelines">The directory each device's pipeline-cache files live under, made absolute here.</param>
    /// <param name="shaders">The directory the shader compiler keeps its bytecode outputs in, made absolute
    /// here.</param>
    /// <exception cref="ArgumentException"><paramref name="compiledWorlds"/>, <paramref name="compilations"/>,
    /// <paramref name="meshes"/>, <paramref name="pipelines"/> or <paramref name="shaders"/> is <see langword="null"/>,
    /// empty or white space.</exception>
    public WorldCacheRoots(string compiledWorlds, string compilations, string meshes, string pipelines, string shaders) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: compiledWorlds);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: compilations);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: meshes);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: pipelines);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: shaders);

        Compilations = Path.GetFullPath(path: compilations);
        CompiledWorlds = Path.GetFullPath(path: compiledWorlds);
        Meshes = Path.GetFullPath(path: meshes);
        Pipelines = Path.GetFullPath(path: pipelines);
        Shaders = Path.GetFullPath(path: shaders);
    }

    /// <summary>Gets the absolute directory held <c>.puck</c> compiles persist in.</summary>
    public string Compilations { get; }
    /// <summary>Gets the absolute directory derived compiled worlds are written to.</summary>
    public string CompiledWorlds { get; }
    /// <summary>Gets the absolute directory the baked-mesh store (<see cref="Puck.SdfVm.SdfMeshStore"/>) keeps its
    /// entries in.</summary>
    public string Meshes { get; }
    /// <summary>Gets whether the boot's shader compiler may run a shader toolchain the machine holds: false for a player
    /// build, which shades with the variants its release prepared (and the interpreter where none applies) and never
    /// compiles on the device.</summary>
    public bool CompilesShaders { get; init; } = true;
    /// <summary>Gets the directory the overlay's glyph packs are cached in, or <see langword="null"/> to cache them beside
    /// the shipped font.</summary>
    public string? Glyphs { get; init; }
    /// <summary>Gets the immutable meshes of a completed player build, if any.</summary>
    public string? PackageMeshes { get; init; }
    /// <summary>Gets the absolute directory each device's driver pipeline cache persists under
    /// (<see cref="Puck.Abstractions.Gpu.GpuPipelineCacheFile"/>): one file a backend, device and kernel set, so a boot
    /// with a new state directory creates its pipelines from the cache an earlier boot of the same build left.</summary>
    public string Pipelines { get; }
    /// <summary>Gets the absolute directory the shader compiler (<see cref="Puck.Shaders.ShaderCompiler"/>) keeps the
    /// bytecode of the kernels and shade specializations it compiles in, keyed by each output's source closure.</summary>
    public string Shaders { get; }
    /// <summary>Gets what the presentation's bakes do about a tier of a mesh the store lacks
    /// (<see cref="Puck.SdfVm.SdfMeshCachePolicy"/>): bake what the view demands, an author's boot; bake every tier of
    /// what it draws, the producer of a shipped cache; or draw stored tiers alone, the build that ships one.</summary>
    public Puck.SdfVm.SdfMeshCachePolicy MeshPolicy { get; init; }
}
