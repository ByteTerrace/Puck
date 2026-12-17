using Puck.Confinement;
using Puck.Shaders;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

/// <summary>One file the C# model owns: its repository-relative path and the generator that writes its text.</summary>
/// <param name="Path">The file's repository-relative path, with forward slashes.</param>
/// <param name="Generate">Regenerates the file's text, with LF line endings, from the live types.</param>
public sealed record ShaderDeclaration(string Path, Func<string> Generate);
/// <summary>
/// The one list of every HLSL declaration the C# model owns, and the generator the kernel builds and
/// <c>puck generate shaders</c> both run: <c>sdf-isa.hlsli</c> (<see cref="SdfIsaHlsl"/>), the field's dispatch and operand
/// includes (<see cref="SdfFieldHlsl"/>) and <c>sdf-render.hlsli</c>
/// (<see cref="SdfRenderHlsl"/>), the bake's edge-root search (<see cref="SdfEdgeRoot.GenerateHlsl"/>), the sky's kind table
/// (<c>sdf-sky-kinds.hlsli</c> and <c>sky/sdf-sky-kind-table.hlsli</c>, <see cref="SdfSkyKindsHlsl"/>), the R2 dither's
/// increments (<see cref="ShaderLowDiscrepancyHlsl"/>), the Y'CbCr and Rec. 709 luma weights (<see cref="ShaderLumaHlsl"/>), the instruction
/// set's recorded
/// fingerprint (<see cref="SdfIsaHlsl.FingerprintSourcePath"/>), and every generated shader interface
/// (<see cref="ShaderInterfaceHlsl"/>) the model declares: each engine package's with pass-group members, found by its
/// interface's file name, and the SDF engine kernels' (<see cref="SdfKernelInterfaces"/>) at the paths they name. The
/// paths of the rest are themselves a declaration (<see cref="ListPath"/>).
/// <para>Every declaration is generated for the model's own instruction set (<see cref="SdfIsaHlsl.DescribeFingerprint"/>),
/// never the recorded one, so one run brings every file level.</para>
/// <para>The model compiles no shader, so a project whose kernels include these files generates them first: it
/// references <c>Puck.Shaders.Generator</c>, whose build runs <see cref="Reconcile"/> over the tree before any kernel
/// compiles. A file that already holds its text is left untouched, so an unchanged model recompiles no kernel.
/// <c>puck generate shaders --check</c> holds the same list to the model, and to what git has staged.</para>
/// </summary>
public static class ShaderDeclarations {
    /// <summary>The suffix of a generated interface include's file name.</summary>
    public const string InterfaceSuffix = ".interface.hlsli";
    /// <summary>The generated list of every owned path that does not carry <see cref="InterfaceSuffix"/>, one a line. With
    /// the suffix it lets a reader that cannot load the model (the World build's key, <c>WorldArtifactKey</c>) tell a
    /// declaration the build rewrites from a source.</summary>
    public const string ListPath = "src/Puck.SdfVm.Model/ShaderDeclarations.generated.txt";

    private const string SourceDirectory = "src";

    /// <summary>Finds every declaration the model owns among a tree's files, and every problem that keeps one from being
    /// generated.</summary>
    /// <param name="files">The tree's files, repository-relative with forward slashes: every <c>*.interface.hlsli</c> is
    /// read from these.</param>
    /// <param name="packages">The engine packages whose declared interfaces are owned includes.</param>
    /// <param name="problems">Receives one line per include no generator owns and per package whose include is missing or
    /// named twice.</param>
    /// <returns>The owned files, <c>sdf-isa.hlsli</c>, <c>sdf-render.hlsli</c>, the fingerprints' record and the sky's kind table first, then the
    /// includes in path order.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static IReadOnlyList<ShaderDeclaration> Of(IReadOnlyList<string> files, RenderGraphPackageCatalog packages, List<string> problems) {
        ArgumentNullException.ThrowIfNull(argument: files);
        ArgumentNullException.ThrowIfNull(argument: packages);
        ArgumentNullException.ThrowIfNull(argument: problems);

        var owned = new SortedDictionary<string, ShaderDeclaration>(comparer: StringComparer.Ordinal);
        var interfaceFiles = files.Where(predicate: static file => file.EndsWith(comparisonType: StringComparison.Ordinal, value: InterfaceSuffix)).ToArray();

        // Every interface the model declares, in one list: each engine package's with pass-group members, found by its
        // include's file name, and the SDF engine kernels', at the paths they name. A package whose interface a kernel
        // include already owns at its fixed path (sdf.world's) is that include, not a second owner. The model's own
        // instruction set, described afresh: the stamp its kernels' interfaces carry and the record the host reads, both
        // from this run's model rather than the recorded value, so one run brings every file level.
        var fingerprint = SdfIsaHlsl.DescribeFingerprint();
        var field = SdfIsaHlsl.DescribeFieldFingerprint();
        var kernelInterfaces = new SdfKernelInterfaces(fieldStamp: SdfIsaHlsl.StampOf(fingerprint: field), stamp: SdfIsaHlsl.StampOf(fingerprint: fingerprint)).Includes;
        var kernelIncludes = kernelInterfaces
            .Select(selector: static include => ShaderFrameInterface.IncludeFileName(interfaceName: include.Interface.Name))
            .ToHashSet(comparer: StringComparer.Ordinal);

        IEnumerable<(string Owner, ShaderInterface Interface, string? Path)> Declared() {
            foreach (var package in packages.Packages.Where(predicate: static package => (package.Members.Count > 0))) {
                var shaderInterface = ShaderPipelineParameterLayout.ForPackage(
                    config: package.Config,
                    members: package.Members,
                    package: package.Id,
                    pushesIndex: package.PushesIndex
                ).Interface;

                if (!kernelIncludes.Contains(item: ShaderFrameInterface.IncludeFileName(interfaceName: shaderInterface.Name))) {
                    yield return (package.Id, shaderInterface, null);
                }
            }
            foreach (var (path, shaderInterface) in kernelInterfaces) {
                yield return (shaderInterface.Name, shaderInterface, path);
            }
        }

        foreach (var (owner, shaderInterface, path) in Declared()) {
            var fileName = ShaderFrameInterface.IncludeFileName(interfaceName: shaderInterface.Name);
            var found = ((path is null)
                ? interfaceFiles.Where(predicate: file => file.EndsWith(comparisonType: StringComparison.Ordinal, value: ("/" + fileName))).ToArray()
                : [path]);

            // A fixed path is always owned, and a missing file there is drift a check reports; a package's include is found
            // by its name, once.
            if (found.Length != 1) {
                problems.Add(item: ((found.Length == 0)
                    ? $"package '{owner}' declares an interface, but no {fileName} is checked in; write it with `puck shaders interface <directory> --package {owner} --write`"
                    : $"package '{owner}' declares an interface, and {found.Length} files are named {fileName}: {string.Join(separator: ", ", values: found)}"));

                continue;
            }

            owned[found[0]] = new ShaderDeclaration(
                Generate: () => ShaderInterfaceHlsl.Generate(shaderInterface: shaderInterface),
                Path: found[0]
            );
        }
        foreach (var file in interfaceFiles.Where(predicate: file => !owned.ContainsKey(key: file))) {
            problems.Add(item: $"{file} is named as a generated interface, but no engine package or engine kernel owns it");
        }

        ShaderDeclaration[] listed = [
            new ShaderDeclaration(Generate: SdfIsaHlsl.Generate, Path: $"{SdfKernelInterfaces.KernelDirectory}/isa/{SdfIsaHlsl.FileName}"),
            .. SdfFieldHlsl.Declarations,
            new ShaderDeclaration(Generate: SdfRenderHlsl.Generate, Path: $"{SdfKernelInterfaces.KernelDirectory}/isa/{SdfRenderHlsl.FileName}"),
            new ShaderDeclaration(Generate: SdfShadeHlsl.Generate, Path: $"{SdfKernelInterfaces.KernelDirectory}/isa/{SdfShadeHlsl.FileName}"),
            new ShaderDeclaration(Generate: SdfMeshBakeTapsHlsl.Generate, Path: $"{SdfKernelInterfaces.KernelDirectory}/isa/{SdfMeshBakeTapsHlsl.FileName}"),
            new ShaderDeclaration(Generate: SdfEdgeRoot.GenerateHlsl, Path: $"{SdfKernelInterfaces.KernelDirectory}/isa/{SdfEdgeRoot.HlslFileName}"),
            new ShaderDeclaration(Generate: () => SdfIsaHlsl.GenerateFingerprintSource(field: field, fingerprint: fingerprint), Path: SdfIsaHlsl.FingerprintSourcePath),
            new ShaderDeclaration(Generate: SdfSkyKindsHlsl.Generate, Path: $"{SdfKernelInterfaces.KernelDirectory}/isa/{SdfSkyKindsHlsl.FileName}"),
            new ShaderDeclaration(Generate: SdfSkyKindsHlsl.GenerateTable, Path: $"{SdfKernelInterfaces.KernelDirectory}/sky/{SdfSkyKindsHlsl.TableFileName}"),
            new ShaderDeclaration(Generate: ShaderLowDiscrepancyHlsl.Generate, Path: ShaderLowDiscrepancyHlsl.Path),
            new ShaderDeclaration(Generate: ShaderLumaHlsl.Generate, Path: ShaderLumaHlsl.Path),
        ];

        return [
            .. listed,
            new ShaderDeclaration(Generate: () => string.Concat(values: listed.Select(selector: static declaration => declaration.Path).Append(element: ListPath).Order(comparer: StringComparer.Ordinal).Select(selector: static path => $"{path}\n")), Path: ListPath),
            .. owned.Values,
        ];
    }
    /// <summary>Names the interfaces the model declares: each engine package that has pass-group members, and each SDF
    /// engine kernel's interface (<see cref="SdfKernelInterfaces.Includes"/>) that no package already names.</summary>
    /// <param name="packages">The engine packages whose declared interfaces are owned includes.</param>
    /// <returns>The packages' ids, in catalog order, then the kernel interfaces' names, in declaration order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="packages"/> is <see langword="null"/>.</exception>
    public static (IReadOnlyList<string> Packages, IReadOnlyList<string> Kernels) OwnerNames(RenderGraphPackageCatalog packages) {
        ArgumentNullException.ThrowIfNull(argument: packages);

        var kernels = new SdfKernelInterfaces(fieldStamp: SdfIsaHlsl.StampOf(fingerprint: SdfIsaHlsl.DescribeFieldFingerprint()), stamp: SdfIsaHlsl.StampOf(fingerprint: SdfIsaHlsl.DescribeFingerprint())).Includes
            .Select(selector: static include => include.Interface.Name)
            .ToArray();
        var kernelNames = kernels.ToHashSet(comparer: StringComparer.Ordinal);

        return (
            [.. packages.Packages
                .Where(predicate: static package => (package.Members.Count > 0))
                .Where(predicate: package => !kernelNames.Contains(item: ShaderPipelineParameterLayout.ForPackage(config: package.Config, members: package.Members, package: package.Id, pushesIndex: package.PushesIndex).Interface.Name))
                .Select(selector: static package => package.Id)],
            kernels
        );
    }
    /// <summary>Lists the interface includes under a tree's <c>src</c> directory, as <see cref="Of"/> reads them: every
    /// <c>*.interface.hlsli</c>, repository-relative with forward slashes, outside a project's <c>bin</c>, <c>obj</c> and
    /// <c>publish</c> build output (a published CLI candidate deploys a copy of every kernel tree beside it).</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <returns>The files, in ordinal order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="repositoryRoot"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<string> InterfaceFiles(string repositoryRoot) {
        ArgumentNullException.ThrowIfNull(argument: repositoryRoot);

        var source = Path.Combine(path1: repositoryRoot, path2: SourceDirectory);

        if (!Directory.Exists(path: source)) {
            return [];
        }

        return [.. Directory.EnumerateFiles(path: source, searchOption: SearchOption.AllDirectories, searchPattern: ("*" + InterfaceSuffix))
            .Select(selector: file => Puck.Abstractions.PuckPaths.Relative(path: file, relativeTo: repositoryRoot))
            .Where(predicate: static file => !file.Split(separator: '/').Any(predicate: static segment => (segment is "bin" or "obj" or "publish")))
            .Order(comparer: StringComparer.Ordinal)];
    }
    /// <summary>Writes every declaration the model owns under a tree whose text differs from the file's, a missing file
    /// included, and leaves every other file untouched, so a build that runs it before its kernels recompiles only the
    /// kernels a changed declaration reaches. Line endings never count as a difference, and each write replaces its file
    /// whole.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="written">Receives the repository-relative path of each file written.</param>
    /// <param name="problems">Receives one line per include no generator owns and per package whose include is missing or
    /// named twice (<see cref="Of"/>).</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static void Reconcile(string repositoryRoot, List<string> written, List<string> problems) {
        ArgumentNullException.ThrowIfNull(argument: repositoryRoot);
        ArgumentNullException.ThrowIfNull(argument: written);
        ArgumentNullException.ThrowIfNull(argument: problems);

        foreach (var declaration in Of(files: InterfaceFiles(repositoryRoot: repositoryRoot), packages: RenderGraphPackageCatalog.Engine, problems: problems)) {
            var path = Path.Combine(path1: repositoryRoot, path2: declaration.Path);
            var text = declaration.Generate();

            if (File.Exists(path: path) && string.Equals(
                a: File.ReadAllText(path: path).ReplaceLineEndings(replacementText: "\n"),
                b: text,
                comparisonType: StringComparison.Ordinal
            )) {
                continue;
            }

            written.Add(item: declaration.Path);
            AtomicFile.WriteAllText(
                contents: text,
                path: path
            );
        }
    }
}
