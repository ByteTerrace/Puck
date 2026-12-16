using Puck.Abstractions;
using Puck.Abstractions.Gpu;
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
    /// <summary>The runtime configuration option (<c>runtimeconfig.json</c>'s <c>configProperties</c>, set by the
    /// build's <c>PuckSpirvOptimization</c> property) that names the DXC optimization level SPIR-V compiles at.</summary>
    public const string SpirvOptimizationOption = "Puck.Shaders.SpirvOptimization";
    /// <summary>The DXC optimization level SPIR-V compiles at when nothing configures one, chosen by measurement
    /// (puck shaders statistics): on RADV, -O3 allocates the two mesh bake kernels 256 VGPRs against 168, four waves per
    /// SIMD instead of six, and leaves every other kernel's registers and spills within a few percent; on NVIDIA the two
    /// levels are even, and -O0 spills less local memory in the same two bake kernels. Both levels compile correct
    /// kernels. Build-time level selection is <c>PuckSpirvOptimization</c> (build/Shaders.targets).</summary>
    public const int DefaultSpirvOptimization = 0;
    /// <summary>The runtime configuration option (<c>runtimeconfig.json</c>'s <c>configProperties</c>, set by the
    /// build's <c>PuckDxilOptimization</c> property) that names the DXC optimization level DXIL compiles at.</summary>
    public const string DxilOptimizationOption = "Puck.Shaders.DxilOptimization";
    /// <summary>The DXC optimization level DXIL compiles at when nothing configures one. A lower level is a diagnostic: a
    /// defect that shows on Direct3D 12 at -O3 and goes at -O0 is one DXC's optimizer or the driver exposes, not one in
    /// the source. Build-time level selection is <c>PuckDxilOptimization</c> (build/Shaders.targets).</summary>
    public const int DefaultDxilOptimization = 3;

    /// <summary>Gets the DXC optimization level, 0 to 3, SPIR-V compiles at in this process: the
    /// <see cref="SpirvOptimizationOption"/> runtime option the build wrote, else
    /// <see cref="DefaultSpirvOptimization"/>.</summary>
    /// <exception cref="InvalidOperationException">The runtime option holds something other than a level from 0 to 3.</exception>
    public static int ConfiguredSpirvOptimization => ConfiguredOptimization(fallback: DefaultSpirvOptimization, option: SpirvOptimizationOption);
    /// <summary>Gets the DXC optimization level, 0 to 3, DXIL compiles at in this process: the
    /// <see cref="DxilOptimizationOption"/> runtime option the build wrote, else
    /// <see cref="DefaultDxilOptimization"/>.</summary>
    /// <exception cref="InvalidOperationException">The runtime option holds something other than a level from 0 to 3.</exception>
    public static int ConfiguredDxilOptimization => ConfiguredOptimization(fallback: DefaultDxilOptimization, option: DxilOptimizationOption);
    /// <summary>Returns a DXC optimization level once it is known to be one DXC accepts.</summary>
    /// <param name="level">The level.</param>
    /// <returns><paramref name="level"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="level"/> is not from 0 to 3.</exception>
    public static int CheckedOptimization(int level) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: level);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: level, other: 3);

        return level;
    }
    // The level a runtime option names, or the fallback when the build wrote none.
    private static int ConfiguredOptimization(string option, int fallback) {
        var configured = AppContext.GetData(name: option);

        if (configured is null) { return fallback; }
        if (configured is int number) { return CheckedOptimization(level: number); }
        if (int.TryParse(provider: CultureInfo.InvariantCulture, result: out var parsed, s: configured.ToString(), style: NumberStyles.None)) {
            return CheckedOptimization(level: parsed);
        }

        throw new InvalidOperationException(message: $"Runtime option {option} is '{configured}', not an optimization level from 0 to 3.");
    }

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
    /// <param name="spirvOptimization">The DXC optimization level, 0 to 3, the SPIR-V step compiles at: a compiler's
    /// <see cref="SpirvOptimization"/>.</param>
    /// <param name="dxilOptimization">The DXC optimization level, 0 to 3, the DXIL step compiles at: a compiler's
    /// <see cref="DxilOptimization"/>.</param>
    /// <param name="probeKernel">Whether the stage is a kernel-class probe's, whose SPIR-V step adds
    /// <see cref="ProbeKernelBindings.SpirvOptions"/>.</param>
    /// <returns>The SPIR-V step, then the DXIL step.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="spirvOptimization"/> or
    /// <paramref name="dxilOptimization"/> is not from 0 to 3.</exception>
    public static IReadOnlyList<ShaderCompileStep> StepsOf(ShaderStage stage, string entryPoint, int spirvOptimization, int dxilOptimization, QualityTier? tier = null, bool probeKernel = false) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: entryPoint);
        _ = CheckedOptimization(level: spirvOptimization);
        _ = CheckedOptimization(level: dxilOptimization);

        var profile = ProfileOf(stage: stage);
        string[] defines = ((tier is { } named)
            ? ["-D", $"{QualityTiers.Define}={QualityTiers.DefineValue(tier: named).ToString(provider: CultureInfo.InvariantCulture)}"]
            : []);

        // Both targets pin the capability floor, an explicit optimization level and 16-bit types. SPIR-V renames the entry
        // point to main; the vk:: attributes are SPIR-V's alone, so DXIL suppresses the warning that it ignores them.
        // Each target's level is the build's (DefaultSpirvOptimization and DefaultDxilOptimization say why each defaults as
        // it does); SPIR-V at -O0 still legalizes.
        return [
            new ShaderCompileStep(
                Options: ["-spirv", $"-fspv-target-env=vulkan{VulkanVersion}", "-fspv-entrypoint-name=main", "-enable-16bit-types", $"-O{spirvOptimization.ToString(provider: CultureInfo.InvariantCulture)}", "-T", profile, "-E", entryPoint, .. defines, .. (probeKernel ? ProbeKernelBindings.SpirvOptions : [])],
                Tool: DxcTool
            ),
            new ShaderCompileStep(
                Options: ["-Wno-ignored-attributes", "-enable-16bit-types", $"-O{dxilOptimization.ToString(provider: CultureInfo.InvariantCulture)}", "-T", profile, "-E", entryPoint, .. defines],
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
    public ShaderCompileIdentity Identify(ShaderCompilationRequest request, ShaderSourceClosure closure) {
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
                    dxilOptimization: DxilOptimization,
                    entryPoint: stage.EntryPoint,
                    probeKernel: stage.ProbeKernel,
                    spirvOptimization: SpirvOptimization,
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
