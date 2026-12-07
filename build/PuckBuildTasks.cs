using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

using Puck;
using Puck.Cli.Architecture;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;
using Microsoft.Win32.SafeHandles;

/// <summary>
/// The repository's one MSBuild task (<c>build/PuckBuildTasks.targets</c>): every build operation the tree runs in
/// its own code, chosen by <see cref="Operation"/>, with the union of their parameters.
/// </summary>
/// <remarks>
/// <c>build/PuckBuildTasks.targets</c> compiles this file once per version of it into <c>build/obj/build-tasks/</c>, and
/// every build node loads that assembly, against the classic <c>mscorlib</c> and <c>netstandard</c> facades. Each
/// operation is its own class below and runs as itself, on this task's build engine.
/// <list type="bullet">
/// <item><c>architecture</c>: <see cref="PuckArchitectureGate"/>.</item>
/// <item><c>denied-api</c>: <see cref="PuckArchitectureDeniedApiGate"/>.</item>
/// <item><c>shaders</c>: <see cref="PuckShaderBuild"/>, which cancels with the build.</item>
/// <item><c>source-tree</c>: the commit and uncommitted-input fingerprint an executable is stamped with
/// (<c>build/SourceTreeStamp.cs</c>).</item>
/// <item><c>d3d11-compile</c> and <c>d3d11-collect</c>: <see cref="PuckCompileDirect3D11Kernels"/> and
/// <see cref="PuckCollectDirect3D11Kernels"/>, whose bytecode is <see cref="Bytecode"/>.</item>
/// </list>
/// </remarks>
public sealed class PuckBuildTask : Task, ICancelableTask {
    private volatile PuckShaderBuild m_shaders;
    private volatile bool m_cancelled;

    /// <summary>The operation to run.</summary>
    public string Operation { get; set; } = "";

    /// <summary>See <see cref="PuckArchitectureGate.DeclaredReferences"/>.</summary>
    public ITaskItem[] DeclaredReferences { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>See <see cref="PuckArchitectureGate.Kind"/>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>See <see cref="PuckArchitectureGate.Kinds"/>.</summary>
    public ITaskItem[] Kinds { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>See <see cref="PuckArchitectureGate.Layer"/>.</summary>
    public string Layer { get; set; } = "";
    /// <summary>See <see cref="PuckArchitectureGate.Layers"/>.</summary>
    public ITaskItem[] Layers { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>See <see cref="PuckArchitectureGate.Profiles"/>.</summary>
    public ITaskItem[] Profiles { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>See <see cref="PuckArchitectureGate.Provider"/>.</summary>
    public string Provider { get; set; } = "";
    /// <summary>See <see cref="PuckArchitectureGate.ProviderAssemblies"/>.</summary>
    public ITaskItem[] ProviderAssemblies { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>The project's full path, for the architecture gates' diagnostics.</summary>
    public string ProjectFile { get; set; } = "";
    /// <summary>The project's name, for the architecture gates.</summary>
    public string ProjectName { get; set; } = "";
    /// <summary>See <see cref="PuckArchitectureGate.References"/>.</summary>
    public ITaskItem[] References { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>See <see cref="PuckArchitectureGate.TransitiveReferences"/>.</summary>
    public ITaskItem[] TransitiveReferences { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>See <see cref="PuckArchitectureDeniedApiGate.AssemblyPath"/>.</summary>
    public string AssemblyPath { get; set; } = "";
    /// <summary>See <see cref="PuckArchitectureDeniedApiGate.DeniedApis"/>.</summary>
    public ITaskItem[] DeniedApis { get; set; } = Array.Empty<ITaskItem>();

    /// <summary>See <see cref="PuckShaderBuild.CacheDirectory"/>.</summary>
    public string CacheDirectory { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.DxcCommand"/>.</summary>
    public string DxcCommand { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.Host"/>.</summary>
    public string Host { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.SpirvOptimization"/>.</summary>
    public string SpirvOptimization { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.DxilOptimization"/>.</summary>
    public string DxilOptimization { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.IncludeDirectory"/>.</summary>
    public string IncludeDirectory { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.InputsFile"/>.</summary>
    public string InputsFile { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.LockFile"/>.</summary>
    public string LockFile { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.Mode"/>.</summary>
    public string Mode { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.Outputs"/>.</summary>
    public ITaskItem[] Outputs { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>See <see cref="PuckShaderBuild.ProjectDirectory"/>.</summary>
    public string ProjectDirectory { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.RequestFile"/>.</summary>
    public string RequestFile { get; set; } = "";
    /// <summary>See <see cref="PuckShaderBuild.Tool"/>.</summary>
    public string Tool { get; set; } = "";

    /// <summary>The Direct3D 11 kernel sources, each carrying its <c>Entries</c>.</summary>
    public ITaskItem[] Sources { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>The Direct3D 11 bytecode a <c>d3d11-compile</c> or <c>d3d11-collect</c> produced.</summary>
    [Output]
    public ITaskItem[] Bytecode { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>The commit a <c>source-tree</c> read found at <see cref="ProjectDirectory"/>'s checkout; empty outside one.</summary>
    [Output]
    public string Revision { get; set; } = "";
    /// <summary>The fingerprint of the uncommitted build inputs a <c>source-tree</c> read found; empty for a clean tree.</summary>
    [Output]
    public string Tree { get; set; } = "";

    public override bool Execute() {
        switch (Operation) {
            case "source-tree":
                // An executable is stamped with the tree it was built from (Puck.SourceTreeStamp). Outside a checkout, or
                // with no git, the stamp is empty and nothing later compares it.
                var checkout = SourceTreeStamp.CheckoutAbove(ProjectDirectory);

                if (checkout is null) { return true; }
                if (SourceTreeStamp.TryRead(checkout, out var head, out var tree, out var reason)) {
                    Revision = head;
                    Tree = tree;
                } else {
                    Log.LogMessage(MessageImportance.Low, ("PuckBuildTask source-tree: " + reason));
                }

                return true;
            case "architecture":
                return Run(task: new PuckArchitectureGate {
                    DeclaredReferences = DeclaredReferences,
                    Kind = Kind,
                    Kinds = Kinds,
                    Layer = Layer,
                    Layers = Layers,
                    Profiles = Profiles,
                    Provider = Provider,
                    ProviderAssemblies = ProviderAssemblies,
                    ProjectFile = ProjectFile,
                    ProjectName = ProjectName,
                    References = References,
                    TransitiveReferences = TransitiveReferences,
                });
            case "denied-api":
                return Run(task: new PuckArchitectureDeniedApiGate {
                    AssemblyPath = AssemblyPath,
                    DeniedApis = DeniedApis,
                    ProjectFile = ProjectFile,
                    ProjectName = ProjectName,
                });
            case "shaders":
                var shaders = new PuckShaderBuild {
                    CacheDirectory = CacheDirectory,
                    DxcCommand = DxcCommand,
                    Host = Host,
                    IncludeDirectory = IncludeDirectory,
                    InputsFile = InputsFile,
                    LockFile = LockFile,
                    Mode = Mode,
                    Outputs = Outputs,
                    ProjectDirectory = ProjectDirectory,
                    RequestFile = RequestFile,
                    SpirvOptimization = SpirvOptimization,
                    DxilOptimization = DxilOptimization,
                    Tool = Tool,
                };

                m_shaders = shaders;
                if (m_cancelled) { shaders.Cancel(); }

                return Run(task: shaders);
            case "d3d11-compile":
                var compile = new PuckCompileDirect3D11Kernels { Sources = Sources };
                var compiled = Run(task: compile);

                Bytecode = compile.Bytecode;

                return compiled;
            case "d3d11-collect":
                var collect = new PuckCollectDirect3D11Kernels { Sources = Sources };
                var collected = Run(task: collect);

                Bytecode = collect.Bytecode;

                return collected;
            default:
                Log.LogError(message: ("PuckBuildTask has no operation '" + Operation + "'."));

                return false;
        }
    }
    /// <summary>Cancels a running shader build; the other operations run to completion.</summary>
    public void Cancel() {
        m_cancelled = true;
        m_shaders?.Cancel();
    }

    private bool Run(Task task) {
        task.BuildEngine = BuildEngine;
        task.HostObject = HostObject;

        return task.Execute();
    }
}

/// <summary>
/// The architecture gate. Runs in every in-scope project's build, immediately before <c>CoreCompile</c>,
/// against the resolved reference set, so a transitive edge is checked exactly like a declared one. Policy
/// comes from <c>build/Architecture.props</c> as evaluated MSBuild items; per-project layer and kind
/// declarations are read from the csproj files themselves.
/// </summary>
/// <remarks>
/// <para>The hook point is load-bearing: <c>@(ReferencePathWithRefAssemblies)</c> is empty after
/// <c>ResolveReferences</c> and populated by <c>FindReferenceAssembliesForReferences</c> on the way into the
/// compile, so a gate hooked earlier examines nothing and passes everything. <c>BeforeTargets="CoreCompile"</c>
/// also fires on a fully up-to-date incremental build.</para>
/// <para>Compiled against the classic framework facades (<c>build/PuckBuildTasks.targets</c>), which resolve
/// <c>System.Xml.Linq</c> but not <c>System.Text.Json</c>; that is why the ledger is an MSBuild props file. The file
/// is outside the repository's analyzer and nullable context.</para>
/// </remarks>
public sealed class PuckArchitectureGate : Task {
    private readonly Dictionary<string, ArchitectureProject> m_facts = new Dictionary<string, ArchitectureProject>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// This project's <c>@(ProjectReference)</c> as MSBuild evaluated it, which includes an edge contributed by
    /// an <c>&lt;Import&gt;</c> that reading the csproj text would miss. Semantics come from MSBuild; the csproj
    /// text is read only for provenance, where being incomplete degrades a message rather than a verdict.
    /// </summary>
    public ITaskItem[] DeclaredReferences { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>The kind taxonomy: <c>Include</c> is the kind, <c>Ranked</c> is "true" or "false".</summary>
    public ITaskItem[] Kinds { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>This project's declared <c>&lt;PuckKind&gt;</c>.</summary>
    public string Kind { get; set; } = "";
    /// <summary>This project's declared <c>&lt;PuckLayer&gt;</c>, empty for a terminal kind.</summary>
    public string Layer { get; set; } = "";
    /// <summary>The layer taxonomy: <c>Include</c> is the row name, <c>Rank</c> its index from the top.</summary>
    public ITaskItem[] Layers { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>Lane profiles: <c>Include</c> is the project, <c>Forbid</c> a semicolon list of projects and layer rows its closure must not hold, and <c>Allow</c>, when present, the only projects it may hold.</summary>
    public ITaskItem[] Profiles { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>This project's declared <c>&lt;PuckProvider&gt;</c>: the deployment or identity provider it implements, empty for a
    /// provider-neutral project.</summary>
    public string Provider { get; set; } = "";
    /// <summary>Provider SDKs: <c>Include</c> is the provider, <c>Assemblies</c> a semicolon list of assembly-name prefixes that
    /// belong to it. A provider-neutral project's resolved references must hold none of them, except tests.</summary>
    public ITaskItem[] ProviderAssemblies { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>This project's full path, used for provenance and for the diagnostic's file position.</summary>
    public string ProjectFile { get; set; } = "";
    /// <summary>This project's name.</summary>
    public string ProjectName { get; set; } = "";
    /// <summary>
    /// The project references the SDK appends to <c>@(ProjectReference)</c> from the assets file
    /// (<c>@(_TransitiveProjectReferences)</c>) because a referenced project holds them. This project inherits
    /// them; it does not name them. Empty when the SDK stops producing the item, which leaves every evaluated
    /// reference counted as named here.
    /// </summary>
    public ITaskItem[] TransitiveReferences { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>
    /// The WHOLE resolved reference set, unfiltered. Project-produced items carry
    /// <c>MSBuildSourceProjectFile</c> — the csproj that produced the assembly, which is what makes the
    /// referenced project's own declaration readable from here — and items without it are reached by some
    /// other route, which is itself a finding rather than a reason to skip them.
    /// </summary>
    public ITaskItem[] References { get; set; } = Array.Empty<ITaskItem>();

    public override bool Execute() {
        var model = new ArchitectureModel();
        foreach (var kind in Kinds) { model.Kinds[kind.ItemSpec] = ArchitectureModel.Equal(kind.GetMetadata("Ranked"), "true"); }
        foreach (var layer in Layers) { model.Ranks[layer.ItemSpec] = int.Parse(layer.GetMetadata("Rank")); }
        foreach (var profile in Profiles) { model.Profiles[profile.ItemSpec] = new ArchitectureProfile { Allow = ArchitectureModel.Split(profile.GetMetadata("Allow")), Forbid = ArchitectureModel.Split(profile.GetMetadata("Forbid")) }; }
        foreach (var provider in ProviderAssemblies) { model.Providers[provider.ItemSpec] = ArchitectureModel.Split(provider.GetMetadata("Assemblies")); }
        var own = new ArchitectureProject { File = ProjectFile, Name = ProjectName, Kind = Kind, Layer = Layer, Provider = Provider };
        var closure = ReadClosure(ok: out var ok);
        foreach (var failure in model.Check(own, closure, EvaluatedReferenceNames(), References.Select(r => Path.GetFileNameWithoutExtension(r.ItemSpec)))) {
            LogViolation(code: failure.Code, message: failure.Message + (failure.Target.Length == 0 ? "" : " Arrives by: " + DescribePath(failure.Target)));
            ok = false;
        }
        return ok;
    }

    /// <summary>
    /// The names this project references directly, from MSBuild's evaluated <c>@(ProjectReference)</c> rather
    /// than the csproj text, so an edge contributed by an <c>&lt;Import&gt;</c> counts. An item the SDK appended
    /// from <see cref="TransitiveReferences"/> is inherited, not named, unless the csproj declares it too.
    /// </summary>
    private HashSet<string> EvaluatedReferenceNames() {
        var inherited = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);
        var own = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var reference in TransitiveReferences) {
            _ = inherited.Add(item: Path.GetFileNameWithoutExtension(path: reference.ItemSpec));
        }

        foreach (var edge in DeclaredEdges(projectFile: ProjectFile)) {
            _ = own.Add(item: edge.Name);
        }

        foreach (var reference in DeclaredReferences) {
            var name = Path.GetFileNameWithoutExtension(path: reference.ItemSpec);

            if (inherited.Contains(item: name) && !own.Contains(item: name)) {
                continue;
            }

            _ = names.Add(item: name);
        }

        return names;
    }
    private static IReadOnlyList<ArchitectureEdge> DeclaredEdges(string projectFile) => ArchitectureModel.ReadProject(projectFile).DeclaredEdges.Where(e => e.OutputAssembly).ToArray();
    /// <summary>
    /// The resolved Puck closure, and the place PUCKARCH006 is raised: a Puck assembly that arrives by any
    /// route OTHER than a project reference is refused on the spot, before its layer is ever considered.
    /// </summary>
    /// <remarks>
    /// Checking the layer of a raw DLL would be the wrong repair. The defect the review found is not that a
    /// smuggled reference lands on the wrong row — it is that the project system stops describing the graph
    /// at all, so every later rule is reasoning about a picture that no longer matches the compile. Refusing
    /// the ROUTE is both simpler and stronger than policing its destination, and it closes the package case
    /// with the same sentence.
    /// </remarks>
    private List<ArchitectureProject> ReadClosure(out bool ok) {
        var closure = new List<ArchitectureProject>();
        var seen = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        ok = true;

        foreach (var reference in References) {
            var source = reference.GetMetadata(metadataName: "MSBuildSourceProjectFile");
            var identity = Path.GetFileNameWithoutExtension(path: reference.ItemSpec);

            if (string.IsNullOrEmpty(value: source)) {
                if (!identity.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "Puck.") || !seen.Add(item: identity)) {
                    continue;
                }

                var route = reference.GetMetadata(metadataName: "ReferenceSourceTarget");

                LogViolation(
                    code: "PUCKARCH006",
                    message:
                        (((((($"{Describe()} resolves the Puck assembly '{identity}' by a route that is not a project reference"
                        + (string.IsNullOrEmpty(value: route) ? " (a raw <Reference>, or a package)" : $" (ReferenceSourceTarget='{route}')"))
                        + $", from '{reference.ItemSpec}'. ")
                        + "There is no csproj line to name here, because nothing declared it as a project edge — that absence IS the finding. ")
                        + "Every architecture rule below this one reads the project graph, so an assembly reached around the project system is ")
                        + "invisible to all of them at once: it defeats the lane profiles, which are the only tier doing security work, and it ")
                        + "carries a backend past the quarantine from any row. Reference the project."));

                ok = false;

                continue;
            }

            var name = Path.GetFileNameWithoutExtension(path: source);

            if (!seen.Add(item: name)) {
                continue;
            }

            closure.Add(item: FactsFor(projectFile: source));
        }

        return closure;
    }
    private ArchitectureProject FactsFor(string projectFile) {
        if (!m_facts.TryGetValue(projectFile, out var facts)) { m_facts[projectFile] = facts = ArchitectureModel.ReadProject(projectFile); }
        return facts;
    }
    /// <summary>
    /// The shortest declared path from this project to <paramref name="target"/>, each hop carrying the csproj
    /// and line that declares it: the resolved set proves an edge exists, only this says where to change it.
    /// </summary>
    private string DescribePath(string target) {
        var queue = new Queue<List<ArchitectureEdge>>();
        var visited = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase) { ProjectName };

        foreach (var edge in DeclaredEdges(projectFile: ProjectFile)) {
            queue.Enqueue(item: new List<ArchitectureEdge> { edge });
        }

        while (queue.Count != 0) {
            var path = queue.Dequeue();
            var last = path[(path.Count - 1)];

            if (string.Equals(a: last.Name, b: target, comparisonType: StringComparison.OrdinalIgnoreCase)) {
                return ((ProjectName + " -> ") + string.Join(separator: " -> ", values: path.Select(selector: e => $"{e.Name} ({Path.GetFileName(path: e.DeclaredIn)}:{e.Line})")));
            }

            if (!visited.Add(item: last.Name)) {
                continue;
            }

            foreach (var next in DeclaredEdges(projectFile: last.ProjectPath)) {
                var extended = new List<ArchitectureEdge>(collection: path) { next };

                queue.Enqueue(item: extended);
            }
        }

        return $"{ProjectName} -> ... -> {target} (no declared path found — the reference resolves but no csproj in the walk declares it, which is itself worth understanding before anything else here is believed)";
    }
    private string Describe() {
        return (string.IsNullOrEmpty(value: Layer) ? $"{ProjectName} ({Kind})" : $"{ProjectName} ({Layer})");
    }
    private void LogViolation(string code, string message) {
        Log.LogError(
            subcategory: null,
            errorCode: code,
            helpKeyword: null,
            file: ProjectFile,
            lineNumber: 0,
            columnNumber: 0,
            endLineNumber: 0,
            endColumnNumber: 0,
            message: message);
    }


}
/// <summary>
/// The denied-API gate: after a project compiles, reads its OUTPUT ASSEMBLY's own assembly-reference table and
/// fails when it names an assembly <c>build/Architecture.props</c> denies that project.
/// </summary>
/// <remarks>
/// <para>Hooked at <c>AfterTargets="CoreCompile"</c>, not before: a denied assembly such as <c>System.Console</c>
/// arrives through the shared framework, never a <c>&lt;ProjectReference&gt;</c>, so <see cref="PuckArchitectureGate"/>'s
/// resolved-closure walk cannot see it at all. Only the compiled output records whether the code actually pulled a
/// member from it in — the C# compiler emits an assembly-reference row only for an assembly a type or member is
/// actually read from, never for one merely available at compile time — so the check has to run once that output
/// exists.</para>
/// <para>Compiled with <see cref="PuckArchitectureGate"/>, so it is outside the repository's analyzer and nullable
/// context too.</para>
/// </remarks>
public sealed class PuckArchitectureDeniedApiGate : Task {
    /// <summary>The freshly compiled output assembly to inspect (<c>@(IntermediateAssembly)</c>).</summary>
    public string AssemblyPath { get; set; } = "";
    /// <summary>The denial ledger: <c>Include</c> is the denied project, <c>Type</c> the denied assembly's name, <c>Enabled</c> "true" or "false".</summary>
    public ITaskItem[] DeniedApis { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>This project's full path, used for the diagnostic's file position.</summary>
    public string ProjectFile { get; set; } = "";
    /// <summary>This project's name.</summary>
    public string ProjectName { get; set; } = "";

    public override bool Execute() {
        var denials = DeniedApis
            .Where(predicate: d => string.Equals(a: d.ItemSpec, b: ProjectName, comparisonType: StringComparison.OrdinalIgnoreCase))
            .Where(predicate: d => string.Equals(a: d.GetMetadata(metadataName: "Enabled"), b: "true", comparisonType: StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if ((denials.Length == 0) || string.IsNullOrEmpty(value: AssemblyPath) || !File.Exists(path: AssemblyPath)) {
            return true;
        }

        var referenced = ReadAssemblyReferenceNames(assemblyPath: AssemblyPath);
        var ok = true;

        foreach (var denial in denials) {
            var deniedAssembly = denial.GetMetadata(metadataName: "Type");

            if (string.IsNullOrEmpty(value: deniedAssembly) || !referenced.Contains(item: deniedAssembly)) {
                continue;
            }

            Log.LogError(
                subcategory: null,
                errorCode: "PUCKARCH008",
                helpKeyword: null,
                file: ProjectFile,
                lineNumber: 0,
                columnNumber: 0,
                endLineNumber: 0,
                endColumnNumber: 0,
                message:
                    ((string)$"{ProjectName}'s compiled output references the denied assembly '{deniedAssembly}' (build/Architecture.props, PuckArchitectureDeniedApi). Route the call through a seam {ProjectName} already exposes for it and bind the concrete implementation from a composition root or console project the ledger does not deny."));

            ok = false;
        }

        return ok;
    }

    private static HashSet<string> ReadAssemblyReferenceNames(string assemblyPath) {
        var names = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        using var provider = BuildAssembly.OpenMetadata(path: assemblyPath);

        if (provider is null) { return names; }

        var metadata = provider.GetMetadataReader(options: MetadataReaderOptions.Default, utf8Decoder: null);

        foreach (var handle in metadata.AssemblyReferences) {
            var reference = metadata.GetAssemblyReference(handle: handle);

            _ = names.Add(item: metadata.GetString(handle: reference.Name));
        }

        return names;
    }
}

internal static class BuildAssembly {
    internal static MetadataReaderProvider OpenMetadata(string path) {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        using var peReader = new PEReader(peStream: stream, options: PEStreamOptions.PrefetchMetadata);

        return peReader.HasMetadata ? MetadataReaderProvider.FromMetadataImage(image: peReader.GetMetadata().GetContent()) : null;
    }
}

internal static class BuildFile {
    internal static void Publish(string staged, string destination) {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) {
            PublishWindows(staged: staged, destination: Path.GetFullPath(destination));
            return;
        }

        if (!File.Exists(destination)) {
            try { File.Move(staged, destination); return; }
            catch (IOException) when (File.Exists(destination)) { }
        }
        File.Replace(staged, destination, destinationBackupFileName: null);
    }

    private static void PublishWindows(string staged, string destination) {
        const uint deleteAccess = 0x00010000;
        const uint shareAll = 7;
        const uint openExisting = 3;
        const int fileRenameInfoEx = 22;
        const int replaceIfExists = 1;
        const int posixSemantics = 2;

        using var file = CreateFileW(staged, deleteAccess, shareAll, IntPtr.Zero, openExisting, 0, IntPtr.Zero);

        if (file.IsInvalid) { throw RenameError(code: Marshal.GetLastWin32Error()); }

        // FILE_RENAME_INFO stores the UTF-16 name immediately after its byte count, with pointer alignment for RootDirectory.
        var rootOffset = IntPtr.Size;
        var lengthOffset = rootOffset + IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(int);
        var nameLength = destination.Length * sizeof(char);
        var information = new byte[nameOffset + nameLength + sizeof(char)];

        // FileRenameInfoEx keeps existing reader handles on the old file without a gap in the destination name.
        information[0] = replaceIfExists | posixSemantics;
        Buffer.BlockCopy(BitConverter.GetBytes(nameLength), 0, information, lengthOffset, sizeof(int));
        Encoding.Unicode.GetBytes(destination, 0, destination.Length, information, nameOffset);

        // Roslyn prefetches metadata through a handle that denies deletion until the read finishes.
        const int sharingViolation = 32;
        var wait = Stopwatch.StartNew();

        while (!SetFileInformationByHandle(file, fileRenameInfoEx, information, (uint)information.Length)) {
            var code = Marshal.GetLastWin32Error();

            if (code != sharingViolation || wait.ElapsedMilliseconds >= 5000) { throw RenameError(code: code); }
            Thread.Sleep(millisecondsTimeout: 10);
        }
    }

    private static IOException RenameError(int code) => new IOException(new Win32Exception(code).Message);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr attributes, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] information, uint size);
}

/// <summary>
/// Publishes the SDK's reference assembly by renaming a complete, validated file over the destination.
/// An unchanged module version keeps its destination timestamp so downstream compiles stay incremental.
/// </summary>
public sealed class CopyRefAssembly : Task {
    /// <summary>The compiler's intermediate reference assembly.</summary>
    [Required]
    public string SourcePath { get; set; } = "";

    /// <summary>The published reference assembly, also returned to MSBuild for its output and clean lists.</summary>
    [Required]
    [Output]
    public string DestinationPath { get; set; } = "";

    public override bool Execute() {
        try {
            var version = ReadVersion(path: SourcePath);

            if (version == Guid.Empty) {
                throw new BadImageFormatException("The intermediate reference assembly has no module version.", SourcePath);
            }
            if (version == DestinationVersion()) { return true; }

            var staged = DestinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try {
                File.Copy(SourcePath, staged);
                if (ReadVersion(path: staged) != version) {
                    throw new IOException($"'{SourcePath}' changed while its reference assembly was being published.");
                }

                BuildFile.Publish(staged: staged, destination: DestinationPath);

                return true;
            } finally {
                File.Delete(staged);
            }
        } catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is BadImageFormatException) {
            Log.LogError($"Could not publish reference assembly '{DestinationPath}' from '{SourcePath}': {exception.Message}");

            return false;
        }
    }

    private Guid DestinationVersion() {
        try { return ReadVersion(path: DestinationPath); }
        catch (FileNotFoundException) { return Guid.Empty; }
        catch (BadImageFormatException) { return Guid.Empty; }
    }

    private static Guid ReadVersion(string path) {
        using var provider = BuildAssembly.OpenMetadata(path: path);

        if (provider is null) { return Guid.Empty; }

        var metadata = provider.GetMetadataReader(options: MetadataReaderOptions.Default, utf8Decoder: null);

        return metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
    }
}

/// <summary>Collects existing Direct3D 11 entry-point bytecode for packaging, refusing missing or stale outputs without
/// compiling anything. Compilation belongs to the build, so a pack without a build ships exactly the built kernels.</summary>
public sealed class PuckCollectDirect3D11Kernels : Task {
    /// <summary>The kernel sources, each carrying its semicolon-separated <c>Entries</c>.</summary>
    [Required]
    public ITaskItem[] Sources { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>The existing bytecode files, one per source and entry point.</summary>
    [Output]
    public ITaskItem[] Bytecode { get; private set; } = Array.Empty<ITaskItem>();

    public override bool Execute() {
        var outputs = new List<ITaskItem>();

        foreach (var source in Sources) {
            var sourcePath = source.GetMetadata(metadataName: "FullPath");

            foreach (var entry in source.GetMetadata(metadataName: "Entries").Split(options: StringSplitOptions.RemoveEmptyEntries, separator: new[] { ';' })) {
                var output = Path.Combine(
                    path1: Path.GetDirectoryName(path: sourcePath)!,
                    path2: $"{Path.GetFileNameWithoutExtension(path: sourcePath)}.{entry.Trim()}.dxbc"
                );

                if (!File.Exists(path: output) || (File.GetLastWriteTimeUtc(path: output) < File.GetLastWriteTimeUtc(path: sourcePath))) {
                    Log.LogError(message: $"Shader bytecode '{output}' is missing or stale. Build normally before packing or publishing with --no-build.");
                    continue;
                }

                outputs.Add(item: new TaskItem(itemSpec: output));
            }
        }

        Bytecode = outputs.ToArray();

        return !Log.HasLoggedErrors;
    }
}
/// <summary>
/// Compiles each Direct3D 11 compute kernel source's entry points to <c>cs_5_0</c> DXBC at build: the kernel-class probe
/// kernels and the camera frame converter's conversion kernels, which run on a camera graph's own Direct3D 11 device, so
/// a kernel is created from bytecode there and nothing compiles at run time. Each item's <c>Entries</c> metadata lists
/// its entry points; entry <c>e</c> of <c>kernel.hlsl</c> is written to <c>kernel.e.dxbc</c> beside the source, the
/// name <c>ProbeKindManifest.KernelBytecodePath</c> and <c>Win32D3D11CameraFrameConverter</c> read. The compiler is
/// <c>D3DCompile</c> from <c>d3dcompiler_47.dll</c>, which every supported Windows ships. The compile is handed no include
/// handler, so the task expands each quoted <c>#include</c> alone on its line, relative to the file that names it, before
/// the compile; any other <c>#include</c> is refused.
/// </summary>
/// <remarks>An output newer than its source and every file it includes is kept, so an unchanged kernel compiles once.</remarks>
public sealed class PuckCompileDirect3D11Kernels : Task {
    /// <summary>The kernel sources; each carries <c>Entries</c>, its entry points separated by semicolons.</summary>
    [Required]
    public ITaskItem[] Sources { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>The bytecode files, one per source and entry point.</summary>
    [Output]
    public ITaskItem[] Bytecode { get; private set; } = Array.Empty<ITaskItem>();

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr GetBufferPointer(IntPtr blob);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate UIntPtr GetBufferSize(IntPtr blob);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint ReleaseBlob(IntPtr blob);

    [DllImport("d3dcompiler_47.dll", CallingConvention = CallingConvention.StdCall, CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern int D3DCompile(byte[] sourceData, UIntPtr sourceDataSize, string sourceName, IntPtr defines, IntPtr include, string entryPoint, string target, uint flags1, uint flags2, out IntPtr code, out IntPtr errors);

    public override bool Execute() {
        var outputs = new List<ITaskItem>();

        foreach (var source in Sources) {
            var sourcePath = source.GetMetadata(metadataName: "FullPath");
            var entries = source.GetMetadata(metadataName: "Entries").Split(options: StringSplitOptions.RemoveEmptyEntries, separator: new[] { ';' });
            var files = new List<string>();
            byte[] bytes;

            try {
                bytes = Encoding.UTF8.GetBytes(s: Expand(depth: 0, files: files, path: sourcePath));
            } catch (Exception exception) when (exception is InvalidOperationException or IOException) {
                Log.LogError(message: $"Kernel '{sourcePath}': {exception.Message}");
                continue;
            }

            var newest = files.Max(selector: static file => File.GetLastWriteTimeUtc(path: file));

            foreach (var entry in entries) {
                var output = Path.Combine(
                    path1: Path.GetDirectoryName(path: sourcePath)!,
                    path2: $"{Path.GetFileNameWithoutExtension(path: sourcePath)}.{entry.Trim()}.dxbc"
                );

                if (
                    !File.Exists(path: output) ||
                    (File.GetLastWriteTimeUtc(path: output) < newest)
                ) {
                    if (!Compile(
                        entry: entry.Trim(),
                        output: output,
                        source: bytes,
                        sourcePath: sourcePath
                    )) {
                        continue;
                    }
                }

                outputs.Add(item: new TaskItem(itemSpec: output));
            }
        }

        Bytecode = outputs.ToArray();

        return !Log.HasLoggedErrors;
    }

    private const int MaximumIncludeDepth = 8;

    // A quoted include alone on its line, which the compile expands in place: the compiler is handed no include handler,
    // so the task resolves each include itself, relative to the file that names it.
    private static readonly System.Text.RegularExpressions.Regex IncludeLine = new System.Text.RegularExpressions.Regex(
        pattern: "^[ \\t]*#include[ \\t]+\"(?<path>[^\"\\r\\n]+)\"[ \\t]*\\r?$",
        options: (System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Multiline)
    );

    // The file's text with each quoted include replaced by the included file's own expansion, framed by #line directives so
    // the compiler's messages name the file a line is in. Every file read is added to files.
    private static string Expand(string path, List<string> files, int depth) {
        if (depth > MaximumIncludeDepth) {
            throw new InvalidOperationException(message: $"'{path}' is included more than {MaximumIncludeDepth} levels deep.");
        }

        files.Add(item: path);

        var text = File.ReadAllText(path: path);
        var directory = Path.GetDirectoryName(path: path)!;
        var expanded = IncludeLine.Replace(input: text, evaluator: match => {
            var include = Path.GetFullPath(path: Path.Combine(path1: directory, path2: match.Groups["path"].Value));
            var line = (text.Take(count: match.Index).Count(predicate: static character => (character == '\n')) + 2);

            return $"#line 1 \"{include.Replace(oldValue: "\\", newValue: "/")}\"\n{Expand(depth: (depth + 1), files: files, path: include)}\n#line {line} \"{path.Replace(oldValue: "\\", newValue: "/")}\"";
        });

        if (expanded.IndexOf(value: "#include", comparisonType: StringComparison.Ordinal) >= 0) {
            throw new InvalidOperationException(message: $"'{path}' has an #include other than a quoted file on a line of its own; a Direct3D 11 kernel resolves only those.");
        }

        return expanded;
    }
    private static IntPtr Slot(IntPtr instance, int slot) =>
        Marshal.ReadIntPtr(ptr: Marshal.ReadIntPtr(ptr: instance), ofs: (slot * IntPtr.Size));
    private static void Release(IntPtr blob) {
        if (blob != IntPtr.Zero) {
            // ID3DBlob: IUnknown's QueryInterface, AddRef, Release, then GetBufferPointer and GetBufferSize.
            Marshal.GetDelegateForFunctionPointer<ReleaseBlob>(ptr: Slot(instance: blob, slot: 2))(blob);
        }
    }
    private static byte[] Read(IntPtr blob) {
        var pointer = Marshal.GetDelegateForFunctionPointer<GetBufferPointer>(ptr: Slot(instance: blob, slot: 3))(blob);
        var size = Marshal.GetDelegateForFunctionPointer<GetBufferSize>(ptr: Slot(instance: blob, slot: 4))(blob);
        var bytes = new byte[checked((int)size.ToUInt64())];

        Marshal.Copy(source: pointer, destination: bytes, startIndex: 0, length: bytes.Length);

        return bytes;
    }
    private bool Compile(byte[] source, string sourcePath, string entry, string output) {
        var result = D3DCompile(
            code: out var code,
            defines: IntPtr.Zero,
            entryPoint: entry,
            errors: out var errors,
            flags1: 0,
            flags2: 0,
            include: IntPtr.Zero,
            sourceData: source,
            sourceDataSize: new UIntPtr(value: ((uint)source.Length)),
            sourceName: Path.GetFileName(path: sourcePath),
            target: "cs_5_0"
        );

        try {
            if (result < 0) {
                var message = ((errors == IntPtr.Zero)
                    ? $"HRESULT 0x{result:X8}"
                    : Encoding.UTF8.GetString(bytes: Read(blob: errors)).Trim());

                Log.LogError(message: $"Kernel '{sourcePath}' entry '{entry}' does not compile at cs_5_0: {message}");

                return false;
            }

            var temporary = (output + ".tmp");

            // The bytecode ships as content, so every output that ships it is a hard link to this file: deleting it and
            // moving the new bytes in replaces it, where a copy over it would rewrite every linked output in place. The
            // task compiles against a framework whose File.Move cannot overwrite.
            File.WriteAllBytes(path: temporary, bytes: Read(blob: code));
            File.Delete(path: output);
            File.Move(destFileName: output, sourceFileName: temporary);

            return true;
        } finally {
            Release(blob: code);
            Release(blob: errors);
        }
    }
}

/// <summary>
/// Hosts one project's shader build: runs <c>Puck.Shaders.Generator compile</c> or <c>check</c> over the project's
/// outputs and answers the compiler's core requests from MSBuild's own core budget (<see cref="IBuildEngine9"/>), so
/// every shader project of a parallel build shares the machine's cores instead of each starting its own number of
/// compilers. Everything else the build does, it does in the generator, through the one <c>ShaderCompiler</c>.
/// </summary>
/// <remarks>
/// The protocol is line-based. On standard output, <c>##puck-cores request &lt;n&gt;</c> asks for up to n more cores,
/// answered on standard input by <c>granted &lt;k&gt;</c>, and <c>##puck-cores release &lt;n&gt;</c> returns cores.
/// Only the first request reaches MSBuild: it is guaranteed not to wait for cores. Later requests are refused, since
/// MSBuild offers no way to cancel a blocked request and joining one can prevent the task from returning. The compiler
/// finishes on its initial grant, returning unused cores as work completes. Every other line is a message, and a line
/// in MSBuild's canonical error format is logged as an error. Cancellation asks the generator to join its compilers;
/// a generator that does not exit within ten seconds has its process tree killed.
/// </remarks>
public sealed class PuckShaderBuild : Task, ICancelableTask {
    private const string Prefix = "##puck-cores ";

    private readonly object m_gate = new object();

    private Process m_process;
    private volatile bool m_cancelled;
    private int m_held;
    private bool m_requested;

    /// <summary>The <c>dotnet</c> host that runs the generator.</summary>
    [Required]
    public string Host { get; set; } = "";
    /// <summary>The generator assembly.</summary>
    [Required]
    public string Tool { get; set; } = "";
    /// <summary><c>compile</c> or <c>check</c>.</summary>
    [Required]
    public string Mode { get; set; } = "";
    /// <summary>The project's directory.</summary>
    [Required]
    public string ProjectDirectory { get; set; } = "";
    /// <summary>The project's shader publication lock.</summary>
    [Required]
    public string LockFile { get; set; } = "";
    /// <summary>Where the request lines are written for the generator to read.</summary>
    [Required]
    public string RequestFile { get; set; } = "";
    /// <summary>Every output, with its <c>Stage</c>, <c>Backend</c> (a <c>ShaderTarget</c>) and <c>SourcePath</c> metadata.
    /// Empty when the project's last stage source was deleted, so the build still removes the bytecode it wrote.</summary>
    public ITaskItem[] Outputs { get; set; } = Array.Empty<ITaskItem>();
    /// <summary>The shader cache directory, or empty for the compiler's per-user default.</summary>
    public string CacheDirectory { get; set; } = "";
    /// <summary>The <c>dxc</c> command.</summary>
    public string DxcCommand { get; set; } = "";
    /// <summary>Where a compile writes every file it read once it succeeds, or empty for none.</summary>
    public string InputsFile { get; set; } = "";
    /// <summary>The include directory every stage source resolves a shared header through, or empty for none.</summary>
    public string IncludeDirectory { get; set; } = "";
    /// <summary>The DXC optimization level, 0 to 3, SPIR-V compiles at (<c>$(PuckSpirvOptimization)</c>), or empty for
    /// the compiler's default.</summary>
    public string SpirvOptimization { get; set; } = "";
    /// <summary>The DXC optimization level, 0 to 3, DXIL compiles at (<c>$(PuckDxilOptimization)</c>), or empty for the
    /// compiler's default.</summary>
    public string DxilOptimization { get; set; } = "";

    /// <inheritdoc/>
    public override bool Execute() {
        var requestPath = ((Path.GetFullPath(path: RequestFile) + ".") + Guid.NewGuid().ToString(format: "N"));

        try {
            return ExecuteBuild(requestPath: requestPath);
        } finally {
            try {
                StopCompiler();
                if (m_process is not null) { m_process.WaitForExit(); }
            } finally {
                try { ReleaseHeld(); } finally {
                    lock (m_gate) {
                        if (m_process is not null) { m_process.Dispose(); m_process = null; }
                    }
                    if (File.Exists(path: requestPath)) { File.Delete(path: requestPath); }
                }
            }
        }
    }

    private bool ExecuteBuild(string requestPath) {
        var request = new StringBuilder();

        foreach (var output in (Outputs ?? Array.Empty<ITaskItem>())) {
            request.Append(value: output.GetMetadata(metadataName: "Stage")).Append(value: '\t').Append(value: output.GetMetadata(metadataName: "Backend")).Append(value: '\t')
                .Append(value: Path.GetFullPath(path: output.GetMetadata(metadataName: "SourcePath"))).Append(value: '\t').Append(value: output.GetMetadata(metadataName: "FullPath"));

            // A probe kernel's output names its entry point (ShaderBuildOutput.KernelEntry).
            var kernelEntry = output.GetMetadata(metadataName: "KernelEntry");

            if (kernelEntry.Length != 0) { request.Append(value: '\t').Append(value: kernelEntry); }
            request.Append(value: '\n');
        }
        Directory.CreateDirectory(path: Path.GetDirectoryName(path: requestPath));
        File.WriteAllText(requestPath, request.ToString());

        var start = new ProcessStartInfo(fileName: Host) {
            RedirectStandardError = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8,
            UseShellExecute = false,
            WorkingDirectory = ProjectDirectory,
        };

        var arguments = new StringBuilder();

        var argumentList = new System.Collections.Generic.List<string> { Tool, Mode, "--project", ProjectDirectory, "--request", requestPath, "--lock", LockFile, "--cache", CacheDirectory, "--dxc", DxcCommand };

        if (!string.IsNullOrEmpty(value: InputsFile)) {
            argumentList.Add(item: "--inputs");
            argumentList.Add(item: InputsFile);
        }
        if (!string.IsNullOrEmpty(value: IncludeDirectory)) {
            argumentList.Add(item: "--include");
            argumentList.Add(item: IncludeDirectory);
        }
        if (!string.IsNullOrEmpty(value: SpirvOptimization)) {
            argumentList.Add(item: "--spirv-optimization");
            argumentList.Add(item: SpirvOptimization);
        }
        if (!string.IsNullOrEmpty(value: DxilOptimization)) {
            argumentList.Add(item: "--dxil-optimization");
            argumentList.Add(item: DxilOptimization);
        }
        foreach (var argument in argumentList) {
            arguments.Append(value: ((arguments.Length == 0) ? "" : " ")).Append(value: Quote(argument: argument));
        }
        start.Arguments = arguments.ToString();

        lock (m_gate) {
            if (m_cancelled) {
                return false;
            }
            m_process = Process.Start(startInfo: start);
        }
        m_process.ErrorDataReceived += (_, received) => { if (received.Data is not null) { Log.LogMessageFromText(lineOfText: received.Data, messageImportance: MessageImportance.High); } };
        m_process.BeginErrorReadLine();

        string line;

        while ((line = m_process.StandardOutput.ReadLine()) is not null) {
            if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: (Prefix + "request "))) {
                Grant(count: int.Parse(s: line.Substring(startIndex: (Prefix + "request ").Length)));
            } else if (line.StartsWith(comparisonType: StringComparison.Ordinal, value: (Prefix + "release "))) {
                Release(count: int.Parse(s: line.Substring(startIndex: (Prefix + "release ").Length)));
            } else {
                Log.LogMessageFromText(lineOfText: line, messageImportance: ((line.StartsWith(comparisonType: StringComparison.Ordinal, value: "Compiled ") || (line.IndexOf(comparisonType: StringComparison.Ordinal, value: " shader output(s): ") >= 0)) ? MessageImportance.High : MessageImportance.Normal));
            }
        }
        m_process.WaitForExit();

        // A generator that fails without a line in MSBuild's error format (a host that cannot start the tool, a crash)
        // still fails the build by name: a task never returns false without an error.
        if ((m_process.ExitCode != 0) && !Log.HasLoggedErrors && !m_cancelled) {
            Log.LogError(message: ("The shader build (" + Mode + ") exited with code " + m_process.ExitCode + " without reporting an error; its output is logged above. Tool: " + Tool));
        }

        return ((m_process.ExitCode == 0) && !Log.HasLoggedErrors && !m_cancelled);
    }
    private void Grant(int count) {
        var granted = 0;

        try {
            if (!m_requested && !m_cancelled && (count > 0)) {
                m_requested = true;
                if (BuildEngine is IBuildEngine9 engine) {
                    granted = engine.RequestCores(requestedCores: count);
                    lock (m_gate) { m_held += granted; }
                } else {
                    granted = 1;
                }
            }
        } catch (Exception exception) {
            Log.LogMessage(MessageImportance.Low, "Shader core request ended: {0}", exception.Message);
        }
        lock (m_gate) {
            try {
                m_process.StandardInput.WriteLine(value: ((granted > 0) ? ("granted " + granted) : "closed"));
                m_process.StandardInput.Flush();
            } catch (Exception exception) when (((exception is IOException) || (exception is ObjectDisposedException) || (exception is InvalidOperationException))) {
                // Execute releases the grant even if cancellation closed the transport before the answer arrived.
            }
        }
    }
    private void ReleaseHeld() {
        lock (m_gate) {
            if (m_held > 0) {
                ((IBuildEngine9)BuildEngine).ReleaseCores(coresToRelease: m_held);
                m_held = 0;
            }
        }
    }
    private void Release(int count) {
        lock (m_gate) {
            count = Math.Min(val1: count, val2: m_held);
            if (count <= 0) { return; }
            ((IBuildEngine9)BuildEngine).ReleaseCores(coresToRelease: count);
            m_held -= count;
        }
    }

    /// <summary>Cancels the generator, with a bounded process-tree kill fallback; <see cref="Execute"/> returns false.</summary>
    public void Cancel() {
        lock (m_gate) {
            m_cancelled = true;
        }
        StopCompiler();
    }

    // Asks a running generator to cancel and join its compilers, then kills its process tree if it has not exited within
    // ten seconds. The wait holds no lock: the reader thread must keep applying the releases the generator writes while
    // it unwinds.
    private void StopCompiler() {
        Process process;

        lock (m_gate) {
            process = m_process;
            if (process is null) { return; }
            try {
                if (process.HasExited) { return; }
                process.StandardInput.WriteLine(value: "cancel");
                process.StandardInput.Flush();
            } catch (Exception exception) when (((exception is IOException) || (exception is InvalidOperationException) || (exception is ObjectDisposedException))) { }
        }
        try {
            if (process.WaitForExit(milliseconds: 10000)) { return; }
            // Kill(bool) takes the compiler's own children with it; an engine on .NET Framework has only Kill().
            var tree = typeof(Process).GetMethod(name: "Kill", types: new[] { typeof(bool) });

            if (tree != null) { tree.Invoke(obj: process, parameters: new object[] { true }); } else { process.Kill(); }
        } catch (Exception exception) when (((exception is InvalidOperationException) || (exception is ObjectDisposedException) || (exception is System.ComponentModel.Win32Exception) || (exception is System.Reflection.TargetInvocationException))) { }
    }
    // One argument as the C runtime's command-line parser reads it back: quoted, with each run of backslashes before a
    // quote, or before the closing quote, doubled.
    private static string Quote(string argument) {
        var quoted = new StringBuilder(value: "\"");
        var backslashes = 0;

        foreach (var character in (argument ?? "")) {
            if (character == '\\') {
                backslashes++;
                continue;
            }
            quoted.Append(repeatCount: ((character == '"') ? ((backslashes * 2) + 1) : backslashes), value: '\\');
            backslashes = 0;
            quoted.Append(value: character);
        }

        return quoted.Append(repeatCount: (backslashes * 2), value: '\\').Append(value: '"').ToString();
    }
}
