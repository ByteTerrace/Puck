using Puck.Hosting;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The residency's sky environment and acquired-image reduction, exporting their three actual buffers. The host
/// supplies the typed fragment to the engine's environment package; consumers select each buffer through an explicit graph
/// read.
/// <para>The sky is double-buffered. The <see cref="Candidate"/> pass renders a changed sky into the candidate map and the
/// <see cref="Reduce"/> pass reduces it to its coefficients, which the host reads back to decide whether the change crosses
/// a display code (<c>SdfSkyEnvironmentRefresh.Decide</c>); neither writes an exported buffer, so a candidate that is
/// skipped leaves every view standing. A frame or two later, a decision to publish runs the <see cref="Publish"/> pass,
/// which copies the candidate map into the exported map and reduces it into the exported coefficients in one dispatch,
/// so no reader sees a half-written map. A first render, a forgotten publication or a panorama runs all three in one
/// frame.</para></summary>
public static class SdfSkyEnvironmentGraph {
    /// <summary>The pass rendering a candidate sky, and the retained two-plane candidate map it writes.</summary>
    public const string Candidate = "candidate";
    /// <summary>The candidate map's nine coefficients, which the host reads back for its decision.</summary>
    public const string CandidateCoefficients = "candidateCoefficients";
    /// <summary>The pass reducing the candidate map to <see cref="CandidateCoefficients"/>.</summary>
    public const string Reduce = "reduce";
    /// <summary>The pass publishing a decided candidate into <see cref="Map"/> and <see cref="Coefficients"/>.</summary>
    public const string Publish = "publish";
    /// <summary>The exported two-plane map version.</summary>
    public const string Map = "map";
    /// <summary>The exported coefficient version.</summary>
    public const string Coefficients = "coefficients";
    /// <summary>The acquired-image reduction and its exported cell and whole-image means.</summary>
    public const string Screens = "screens";
    /// <summary>The current screen reduction read by direct lighting.</summary>
    public const string ScreensInput = "screenEmission";
    /// <summary>The external coefficient dependency in each consuming view.</summary>
    public const string Input = "skyEnvironment";
    /// <summary>The external map dependency in each consuming view.</summary>
    public const string MapInput = "skyEnvironmentMap";

    /// <summary>Gets the graph whose candidate, map, coefficient and screen-emission buffers are borrowed from one
    /// residency.</summary>
    public static RenderGraphPackageFragment Fragment { get; } = new(
        InputVersions: [], OutputVersions: [Coefficients, Map, Screens],
        Resources: [
            new(Name: Candidate, Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: SdfSkyEnvironment.MapBytes,
                StrideBytes: (sizeof(uint) * 2)),
            new(Name: CandidateCoefficients, Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: SdfSkyEnvironment.CoefficientBytes,
                StrideBytes: (sizeof(float) * 4)),
            new(Name: Map, Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: SdfSkyEnvironment.MapBytes,
                StrideBytes: (sizeof(uint) * 2)),
            new(Name: Coefficients, Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: SdfSkyEnvironment.CoefficientBytes,
                StrideBytes: (sizeof(float) * 4)),
            new(Name: Screens, Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: SdfScreenEmission.Bytes,
                StrideBytes: (sizeof(float) * 4)),
        ],
        Passes: [
            new(Name: Candidate, Inputs: [], InputAccesses: [], Outputs: [new ResourceReference(Candidate)],
                OutputAccesses: [RenderGraphPortAccess.ComputeWrite], CountsKernelWork: true, Members: SdfKernelInterfaces.EnvironmentMembers),
            new(Name: Reduce, Inputs: [new ResourceReference(Candidate)], InputAccesses: [RenderGraphPortAccess.ComputeRead],
                Outputs: [new ResourceReference(CandidateCoefficients)], OutputAccesses: [RenderGraphPortAccess.ComputeWrite],
                CountsKernelWork: true, Members: SdfKernelInterfaces.EnvironmentMembers),
            // The publication reads the candidate map; the candidate's coefficients are its input only so the planner keeps
            // the reduction, whose output no other pass reads (the host reads it back), and orders it first.
            new(Name: Publish, Inputs: [new ResourceReference(Candidate), new ResourceReference(CandidateCoefficients)],
                InputAccesses: [RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead],
                Outputs: [new ResourceReference(Map), new ResourceReference(Coefficients)],
                OutputAccesses: [RenderGraphPortAccess.ComputeWrite, RenderGraphPortAccess.ComputeWrite],
                CountsKernelWork: true, Members: SdfKernelInterfaces.EnvironmentMembers),
            new(Name: Screens, Inputs: [], InputAccesses: [], Outputs: [new ResourceReference(Screens)],
                OutputAccesses: [RenderGraphPortAccess.ComputeWrite], CountsKernelWork: true, Members: SdfKernelInterfaces.EnvironmentMembers),
        ]);

    /// <summary>Copies the canonical view's image reads for its shared environment. A world-derived image feeds back
    /// its previous publication: its current render consumes an environment itself. Independent source images retain
    /// their authored current or previous read, and the existing view footprints still demand their producers.</summary>
    /// <param name="set">The existing, validated instance graph before its environment producers are appended.</param>
    /// <param name="view">The canonical view whose screen-source names the environment uses.</param>
    /// <returns>The environment's image reads, without a current dependency back through a world view.</returns>
    public static IReadOnlyList<RenderGraphRead> ReadsOf(RenderGraphInstanceSet set, string view) {
        var world = new bool[set.Instances.Count];

        foreach (var index in set.Order) {
            world[index] = (set.Instances[index].ExternalPackage == RenderGraphPackageCatalog.SdfWorld);
            foreach (var read in set.Reads[index]) {
                if (!read.PreviousFrame && world[read.Producer]) { world[index] = true; }
            }
        }
        var source = set.Instances[set.IndexOf(name: view)];

        return [.. source.Reads.Where(predicate: static read => (read.Kind == ShaderPipelineResourceKind.Image))
            .Select(selector: read => read with { PreviousFrame = (read.PreviousFrame || (read.Producer == view) || world[set.IndexOf(name: read.Producer)]) })];
    }
    /// <summary>Adds the shared environment dependency to the view's lighting and composition passes.</summary>
    /// <param name="fragment">The selected view fragment.</param>
    /// <returns>The same passes and storages with their current environment dependency.</returns>
    public static RenderGraphPackageFragment WithEnvironment(RenderGraphPackageFragment fragment) => fragment with {
        InputVersions = [.. fragment.InputVersions, Input, MapInput, ScreensInput],
        Resources = [.. fragment.Resources, new ShaderPipelineResource(Name: Input,
            Kind: ShaderPipelineResourceKind.Buffer, SizeBytes: SdfSkyEnvironment.CoefficientBytes,
            StrideBytes: (sizeof(float) * 4), Initialization: ShaderPipelineInitialization.External),
            new ShaderPipelineResource(Name: MapInput, Kind: ShaderPipelineResourceKind.Buffer,
                SizeBytes: SdfSkyEnvironment.MapBytes, StrideBytes: (sizeof(uint) * 2),
                Initialization: ShaderPipelineInitialization.External),
            new ShaderPipelineResource(Name: ScreensInput, Kind: ShaderPipelineResourceKind.Buffer,
                SizeBytes: SdfScreenEmission.Bytes, StrideBytes: (sizeof(float) * 4),
                Initialization: ShaderPipelineInitialization.External)],
        Passes = [.. fragment.Passes.Select(selector: static pass => ((pass.Name is SdfWorldPackage.Parts.Views or SdfWorldPackage.Parts.GlassShade or SdfWorldPackage.Parts.Composite)
            ? pass with { Inputs = [.. pass.Inputs, new ResourceReference(Input), new ResourceReference(MapInput), new ResourceReference(ScreensInput)],
                InputAccesses = [.. pass.InputAccesses, RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead, RenderGraphPortAccess.ComputeRead] }
            : pass))],
    };
}
