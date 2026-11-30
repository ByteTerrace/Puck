using Puck.Abstractions;
using System.Globalization;
using Puck.Abstractions.Presentation;

namespace Puck.Shaders;

public sealed partial class ShaderCompiler {
    /// <summary>The Direct3D shader model every stage's DXC profile targets.</summary>
    public const string ShaderModel = "6.6";
    /// <summary>The Vulkan API version every SPIR-V module targets.</summary>
    public const string VulkanVersion = "1.3";
    /// <summary>The DirectX Shader Compiler, which produces SPIR-V and DXIL for every stage.</summary>
    public const string DxcTool = "dxc";

    /// <summary>Returns the DXC target profile a stage compiles under, such as <c>cs_6_6</c>.</summary>
    /// <param name="stage">The stage.</param>
    /// <returns>The profile.</returns>
    public static string ProfileOf(ShaderStage stage) {
        var prefix = stage switch {
            ShaderStage.Vertex => "vs",
            ShaderStage.Fragment => "ps",
            _ => "cs",
        };

        return $"{prefix}_{ShaderModel.Replace(
            newChar: '_',
            oldChar: '.'
        )}";
    }
    /// <summary>Returns the native tool runs that compile one stage to SPIR-V and DXIL, in order. They are the one
    /// statement of the compiler's options: the compiler runs exactly these, the build's compiles among them, each
    /// output's cache key hashes them, and a package manifest records them.</summary>
    /// <param name="stage">The stage.</param>
    /// <param name="entryPoint">The entry point the author declared.</param>
    /// <param name="tier">The quality tier the stage compiles for, which both steps define as
    /// <see cref="QualityTiers.Define"/>, or <see langword="null"/> for the variant no tier names, which defines
    /// nothing.</param>
    /// <returns>The SPIR-V step, then the DXIL step.</returns>
    public static IReadOnlyList<ShaderCompileStep> StepsOf(ShaderStage stage, string entryPoint, QualityTier? tier = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: entryPoint);

        var profile = ProfileOf(stage: stage);
        string[] defines = ((tier is { } named)
            ? ["-D", $"{QualityTiers.Define}={QualityTiers.DefineValue(tier: named).ToString(provider: CultureInfo.InvariantCulture)}"]
            : []);

        // Both targets pin the capability floor, an explicit optimization level and 16-bit types. SPIR-V renames the entry
        // point to main; the vk:: attributes are SPIR-V's alone, so DXIL suppresses the warning that it ignores them.
        // SPIR-V compiles at -O0, which still legalizes: every SDF kernel fits the same register file at -O3, but RADV
        // allocates the mesh bake's kernels 256 VGPRs from the optimized module against 168 from this one, four waves per
        // SIMD instead of six (puck kernel-statistics). A kernel that spills on RADV meets an ACO scheduler defect that
        // miscompiles spilling code (wrong, run-to-run varying samples; ACO_DEBUG=nosched makes it right), reproduced by
        // puck mesh replay-bake on a world.shaders.bake-capture of the moth lab's group -211.
        return [
            new ShaderCompileStep(
                Options: ["-spirv", $"-fspv-target-env=vulkan{VulkanVersion}", "-fspv-entrypoint-name=main", "-enable-16bit-types", "-O0", "-T", profile, "-E", entryPoint, .. defines],
                Tool: DxcTool
            ),
            new ShaderCompileStep(
                Options: ["-Wno-ignored-attributes", "-enable-16bit-types", "-O3", "-T", profile, "-E", entryPoint, .. defines],
                Tool: DxcTool
            ),
        ];
    }
    /// <summary>Returns the entry point a stage source the build compiles declares: <c>VSMain</c>, <c>PSMain</c> or
    /// <c>CSMain</c>.</summary>
    /// <param name="stage">The stage.</param>
    /// <returns>The entry point.</returns>
    public static string BuildEntryPointOf(ShaderStage stage) => stage switch {
        ShaderStage.Vertex => "VSMain",
        ShaderStage.Fragment => "PSMain",
        _ => "CSMain",
    };
    /// <summary>Returns the identity a request compiles under once its closure is collected.</summary>
    /// <param name="request">The request.</param>
    /// <param name="closure">The closure of the request's stage sources.</param>
    /// <returns>The identity.</returns>
    public static ShaderCompileIdentity Identify(ShaderCompilationRequest request, ShaderSourceClosure closure) {
        ArgumentNullException.ThrowIfNull(argument: request);
        ArgumentNullException.ThrowIfNull(argument: closure);

        return new ShaderCompileIdentity(
            Compiler: CompilerVersion,
            Includes: closure.Includes,
            Sources: closure.Sources,
            Stages: request.Stages.Select(selector: stage => new ShaderCompileStage(
                EntryPoint: stage.EntryPoint,
                Profile: ProfileOf(stage: stage.Stage),
                Stage: stage.Stage,
                Steps: StepsOf(
                    entryPoint: stage.EntryPoint,
                    stage: stage.Stage,
                    tier: request.Tier
                )
            )).ToArray()
        );
    }
    /// <summary>Reads the version a native tool reports: the first line <c>--version</c> prints.</summary>
    /// <param name="tool">The tool's name, <see cref="DxcTool"/>.</param>
    /// <param name="cancellationToken">The token that cancels the tool run.</param>
    /// <returns>The version line.</returns>
    /// <exception cref="ShaderToolMissingException">The tool cannot be resolved.</exception>
    /// <exception cref="ShaderClosureRefusedException">The tool ran but reported no version.</exception>
    public async Task<string> ToolVersionAsync(string tool, CancellationToken cancellationToken = default) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: tool);

        var result = await RunToolAsync(
            args: ["--version"],
            cancellationToken: cancellationToken,
            name: tool
        ).ConfigureAwait(continueOnCapturedContext: false);
        var line = ((result.Stdout + "\n") + result.Stderr).Split('\n').Select(selector: static text => text.Trim()).FirstOrDefault(predicate: static text => (text.Length != 0));

        if (
            (result.ExitCode != 0) ||
            (line is null)
        ) {
            throw new ShaderClosureRefusedException(
                code: ShaderClosureRefusedException.PackageCompiler,
                message: $"'{tool}' reported no version (exit code {result.ExitCode.ToString(provider: CultureInfo.InvariantCulture)})."
            );
        }

        return line;
    }

    // Runs one step: its options, then the include directory, the output and the input. Every compile step's tool runs
    // here, so a run is counted here.
    private async Task<ChildProcessResult> RunStepAsync(ShaderCompileStep step, string input, string output, IReadOnlyList<string> includeDirectories, CancellationToken cancellationToken) {
        var args = new List<string>(collection: step.Options);

        foreach (var includeDirectory in includeDirectories) { args.Add(item: ("-I" + includeDirectory)); }

        args.AddRange(collection: ["-Fo", output, input]);

        var result = await RunToolAsync(
            args: args,
            cancellationToken: cancellationToken,
            name: step.Tool
        ).ConfigureAwait(continueOnCapturedContext: false);

        Work.Count(kind: RunsOf(tool: step.Tool));

        return result;
    }
}
