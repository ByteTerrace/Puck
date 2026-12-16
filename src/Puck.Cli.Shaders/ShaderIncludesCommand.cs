using System.CommandLine;
using Puck.SdfVm;
using Puck.Shaders;

namespace Puck.Cli.Shaders;

/// <summary><c>puck generate shaders</c>: writes every file the C# model owns, each regenerated from the live types, or
/// under <c>--check</c> regenerates them in memory and compares, the drift shape <c>puck generate schema --check</c> and
/// <c>puck generate schema --check</c> share. The files are the HLSL declarations <see cref="ShaderDeclarations"/> lists, the one
/// list the kernel builds generate before their kernels compile. A checked-in <c>*.interface.hlsli</c> no generator owns, and a package whose include
/// cannot be found, fail both modes by name. A check also fails on a file that matches the model only in the working
/// tree while its staged copy differs or is missing, since a kernel build writes every declaration the model changed: CI runs the check
/// after its candidate CLI is built, and the commit, not the build, is what it judges. Exit 0 wrote or matched, 1 check
/// found drift or an include is unowned or missing, 2 missing repository root.</summary>
public static class ShaderIncludesCommand {
    private const string Verb = "generate shaders";

    /// <summary>Finds every file the model owns among a tree's files, and every problem that keeps one from being
    /// generated.</summary>
    /// <param name="files">The tree's files, repository-relative with forward slashes: every <c>*.interface.hlsli</c> is
    /// read from these.</param>
    /// <param name="packages">The engine packages whose declared interfaces are owned includes.</param>
    /// <param name="problems">Receives one line per include no generator owns and per package whose include is missing or
    /// named twice.</param>
    /// <returns>The declarations in <see cref="ShaderDeclarations.Of"/>'s order.</returns>
    public static IReadOnlyList<ShaderDeclaration> Includes(IReadOnlyList<string> files, RenderGraphPackageCatalog packages, List<string> problems) =>
        ShaderDeclarations.Of(files: files, packages: packages, problems: problems);
    /// <summary>Writes or checks every include the model owns in a tree.</summary>
    /// <param name="repositoryRoot">The repository root.</param>
    /// <param name="files">The tree's files, repository-relative with forward slashes.</param>
    /// <param name="packages">The engine packages whose declared interfaces are owned includes.</param>
    /// <param name="check">Whether to compare rather than write.</param>
    /// <returns>0 when every include was written or matched and none is unowned or missing, otherwise 1.</returns>
    public static int Run(string repositoryRoot, IReadOnlyList<string> files, RenderGraphPackageCatalog packages, bool check) {
        var problems = new List<string>();
        var includes = Includes(files: files, packages: packages, problems: problems);
        var matched = CliGeneratedFile.WriteOrCheckAll(
            check: check,
            detail: "",
            eachFile: true,
            files: [.. includes.Select(selector: static include => new GeneratedFile(RelativePath: include.Path, Text: include.Generate()))],
            repositoryRoot: repositoryRoot,
            source: "the model",
            verb: Verb
        );

        foreach (var problem in problems) {
            Console.Error.WriteLine(value: $"{Verb}: {problem}.");
        }

        return ((matched && (problems.Count == 0)) ? 0 : 1);
    }
    private static int Run(bool check) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return 2;
        }

        // Tracked and untracked files git does not ignore, so a new include is checked before it is committed and build
        // output never is.
        var listed = CliGit.Run(repositoryRoot, "ls-files", "--cached", "--others", "--exclude-standard", "--", $"*{ShaderDeclarations.InterfaceSuffix}");

        return Run(
            check: check,
            files: [.. listed.Stdout.Split(separator: '\n').Select(selector: static line => line.TrimEnd(trimChar: '\r')).Where(predicate: static line => (line.Length > 0)).Distinct(comparer: StringComparer.Ordinal)],
            packages: RenderGraphPackageCatalog.Engine,
            repositoryRoot: repositoryRoot
        );
    }

    /// <summary>The <c>puck generate shaders</c> product.</summary>
    public static CliGeneratedProduct Product { get; } = new(Create: Create, Run: Run);

    private static Command Create() {
        var command = CliOptions.CheckVerb(
            checkDescription: "Regenerate every include in memory and compare against the working file and, in a git work tree, its staged copy; write nothing, and exit 1 naming each missing or differing file and each interface include no generator owns.",
            description: "Generate the shader includes the C# model owns, or check them.",
            name: "shaders",
            run: Run
        );

        // The owner lists are read from the model when help prints, so they cannot fall behind it.
        command.Detail(detail: () => {
            var (packages, kernels) = ShaderDeclarations.OwnerNames(packages: RenderGraphPackageCatalog.Engine);

            return $"""
            sdf-isa.hlsli (src/Puck.SdfVm/Assets/Shaders/Sdf/isa) is generated by Puck.SdfVm.SdfIsaHlsl
            from the SDF instruction set in Puck.SignedDistance: every enum an instruction word
            carries, and the packed-layout constants the interpreter decodes words with; it is all
            the field interpreter and the mesh bake read. sdf-render.hlsli beside it
            (Puck.SdfVm.SdfRenderHlsl) holds what the renderer alone reads: lights, exposure, the
            visibility record, mesh records, the irradiance volume and the debug views. The
            instruction set's fingerprint, over both files, the sky's kinds and the encoding
            SdfEncodingProbe describes, and the field's fingerprint, over sdf-isa.hlsli and the
            encoding alone, are recorded in src/Puck.SdfVm/SdfIsaFingerprint.cs for the host; the
            first stamps the SDF kernels' interfaces and the second the mesh bake's, so a renderer
            constant moves no stored mesh's key.

            Every generated shader interface (<name>.interface.hlsli) the model declares is owned too,
            in one list: an engine package's with pass-group members, found by its file name, and the SDF
            engine kernels' (declared by Puck.SdfVm.SdfKernelInterfaces) at their fixed paths. A checked-in
            interface include no package or engine kernel owns, or a declared interface whose include is
            missing, fails by name.

            Engine packages with an interface: {string.Join(separator: ", ", values: packages)}
            SDF engine kernels with an interface: {string.Join(separator: ", ", values: kernels)}

            The model lives in Puck.Shaders.Model and Puck.SdfVm.Model, which compile no shader. Every
            project whose kernels include these files references Puck.Shaders.Generator, whose build
            writes each one whose text the model has changed before any kernel compiles, so a kernel
            reading a declaration the model has just gained builds in one pass.
            """;
        });

        return command;
    }
}
