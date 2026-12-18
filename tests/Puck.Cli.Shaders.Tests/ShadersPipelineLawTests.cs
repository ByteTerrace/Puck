using System.Text.Json;
using Puck.Abstractions;
using Puck.Confinement;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Shaders.Tests;

/// <summary><c>puck shaders pipeline --output</c> writes a package that <c>puck shaders pipeline</c> loads from a clean directory,
/// and the shader verbs answer under the shared exit codes: 0 when it compiles, 2 for a refusal. The round trip needs
/// DXC on the search path.</summary>
public sealed class ShadersPipelineLawTests {
    private const string Image = """
        #include "image.interface.hlsli"

        [numthreads(8, 8, 1)]
        void main(uint3 id : SV_DispatchThreadID) {
            output[id.xy] = float4(0.25, 0.5, 0.75, 1.0);
        }
        """;

    private static bool HasDxc() =>
        (Environment.GetEnvironmentVariable(variable: "PATH") ?? string.Empty).Split(options: StringSplitOptions.RemoveEmptyEntries, separator: Path.PathSeparator).Any(predicate: static directory => (File.Exists(path: Path.Combine(path1: directory, path2: "dxc")) || File.Exists(path: Path.Combine(path1: directory, path2: "dxc.exe"))));
    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args) =>
        await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: args));

    [Fact]
    public async Task InterfacePreviewPrintsWhatWriteWillInstallAndLeavesTheDirectoryAlone() {
        using var scratch = new TemporaryDirectory();
        string[] args = ["shaders", "interface", scratch.RootPath, "--package", "overlay"];

        var (preview, output, error) = await RunAsync(args);

        Assert.True(condition: (preview == CliExit.Success), userMessage: error);
        Assert.Empty(collection: Directory.EnumerateFileSystemEntries(path: scratch.RootPath));
        var (written, _, diagnostic) = await RunAsync([.. args, "--write"]);

        Assert.True(condition: (written == CliExit.Success), userMessage: diagnostic);
        var path = Assert.Single(collection: Directory.EnumerateFiles(path: scratch.RootPath, searchPattern: "*.interface.hlsli"));
        var text = File.ReadAllText(path: path);

        Assert.NotEmpty(collection: text);
        Assert.Contains(expectedSubstring: Path.GetFileName(path: path), actualString: output);
        Assert.Contains(actualString: output, expectedSubstring: text);
    }
    [Fact]
    public async Task A_missing_source_is_refused() {
        using var scratch = new TemporaryDirectory(prefix: "puck-cli-package-");
        var root = scratch.PathOf(name: "missing");

        var (exitCode, _, error) = await RunAsync("shaders", "pipeline", Path.Combine(path1: root, path2: "absent.hlsl"), "--output", Path.Combine(path1: root, path2: "package"));

        Assert.Equal(
            actual: exitCode,
            expected: CliExit.Refused
        );
        Assert.Contains(
            actualString: error,
            expectedSubstring: "no such file"
        );
        Assert.False(condition: Directory.Exists(path: root));
    }
    // A missing source, an unknown option value, and a package named by its manifest rather than its directory are
    // refusals, exit 2, never the exit 1 that means a source was compiled and failed.
    [Fact]
    public async Task Compile_and_pipeline_refuse_what_they_cannot_run_with_exit_two() {
        using var scratch = new TemporaryDirectory(prefix: "puck-cli-shaders-");
        var root = scratch.RootPath;

        var manifest = Path.Combine(
            path1: root,
            path2: "puck.shader.package.json"
        );

        File.WriteAllText(
            contents: "{}",
            path: manifest
        );

        foreach (var args in new[] {
            new[] { "shaders", "compile", Path.Combine(path1: root, path2: "absent.hlsl"), "--output", Path.Combine(path1: root, path2: "out") },
            new[] { "shaders", "pipeline", Path.Combine(path1: root, path2: "absent.graph.json") },
            new[] { "shaders", "pipeline", manifest },
        }) {
            var (exitCode, _, error) = await RunAsync(args: args);

            Assert.Equal(
                actual: exitCode,
                expected: CliExit.Refused
            );
            Assert.StartsWith(
                actualString: error,
                expectedStartString: $"puck shaders {args[1]}: "
            );
        }
    }
    // Packaging is pipeline's --output, so its closure root means nothing without it, and a plan printed by --inspect is
    // neither a package nor a JSON outcome: each combination is a usage error, exit 2, before anything compiles.
    [Fact]
    public async Task Package_options_without_a_package_are_usage_errors() {
        using var scratch = new TemporaryDirectory(prefix: "puck-cli-pipeline-");
        var source = Path.Combine(path1: scratch.RootPath, path2: "absent.hlsl");

        Assert.Equal(expected: CliExit.Refused, actual: (await RunAsync("shaders", "pipeline", source, "--root", scratch.RootPath)).ExitCode);
        Assert.Equal(expected: CliExit.Refused, actual: (await RunAsync("shaders", "pipeline", source, "--inspect", "--output", Path.Combine(path1: scratch.RootPath, path2: "package"))).ExitCode);
        Assert.Equal(expected: CliExit.Refused, actual: (await RunAsync("shaders", "pipeline", source, "--inspect", "--json")).ExitCode);
        Assert.Equal(expected: CliExit.Refused, actual: (await RunAsync("shaders", "package", source, "--output", Path.Combine(path1: scratch.RootPath, path2: "package"))).ExitCode);
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: scratch.RootPath, path2: "package")));
    }

    // A sweeper that cannot see the compiler's PID tries this exact removal while the
    // tool still needs the snapshot. Target only this invocation's root, never peers.
    private sealed class SweepingRunner : IShaderProcessRunner {
        public string? Snapshot { get; private set; }

        public Task<ChildProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken) {
            if ((arguments.Count >= 3) && (arguments[^3] == "-Fo")) {
                var root = Path.GetDirectoryName(path: arguments[^2])!;

                Assert.Equal(expected: Path.TrimEndingDirectorySeparator(path: Path.GetTempPath()), actual: Path.GetDirectoryName(path: root));
                Assert.StartsWith(expectedStartString: $"puck-dxc-{Environment.ProcessId}-", actualString: Path.GetFileName(path: root));
                Snapshot = root;
                try {
                    ConfinedDirectory.RemoveTree(path: root, removeLinks: true);
                } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) {
                    // A sweep leaves a held root alone.
                }
            }
            return ChildProcess.RunAsync(arguments: arguments, cancellationToken: cancellationToken, fileName: fileName, input: string.Empty);
        }
    }

    [Fact]
    public async Task A_package_relocates_reloads_and_refuses_an_altered_file() {
        Assert.SkipWhen(
            condition: !HasDxc(),
            reason: "DXC is required to compile the package."
        );

        using var scratch = new TemporaryDirectory(prefix: "puck-cli-package-");
        var root = scratch.RootPath;

        var source = Path.Combine(path1: root, path2: "source", path3: "image.hlsl");
        var package = Path.Combine(path1: root, path2: "package");
        var cache = Path.Combine(path1: root, path2: "cache");

        Directory.CreateDirectory(path: Path.GetDirectoryName(path: source)!);
        File.WriteAllText(
            contents: Image,
            path: source
        );

        var sweep = new SweepingRunner();
        var compiler = new ShaderCompiler(cacheDirectory: scratch.PathOf(name: "swept-cache"), processRunner: sweep);
        var result = await new ShaderPackager(compiler: compiler).BuildAsync(
            cancellationToken: TestContext.Current.CancellationToken, output: scratch.PathOf(name: "swept-package"), source: source);

        Assert.NotNull(@object: sweep.Snapshot);
        Assert.True(condition: (result.Status == ShaderPipelineLoadStatus.Compiled), userMessage: result.Message);
        Assert.False(condition: Directory.Exists(path: sweep.Snapshot));

        var (built, output, diagnostic) = await RunAsync("shaders", "pipeline", source, "--output", package, "--cache", cache, "--json");

        Assert.True(condition: (built == CliExit.Success), userMessage: $"exit {built}: {output} {diagnostic}");

        using (var record = JsonDocument.Parse(json: output)) {
            Assert.Equal(
                actual: record.RootElement.GetProperty(propertyName: "status").GetString(),
                expected: "Compiled"
            );
            Assert.Equal(
                actual: record.RootElement.GetProperty(propertyName: "files").GetInt32(),
                expected: 1
            );
        }

        var relocated = Path.Combine(path1: root, path2: "relocated");

        Directory.Move(
            destDirName: relocated,
            sourceDirName: package
        );
        ConfinedDirectory.RemoveTree(path: Path.GetDirectoryName(path: source)!);
        var (loaded, summary, failure) = await RunAsync("shaders", "pipeline", relocated, "--cache", Path.Combine(path1: root, path2: "clean-cache"));

        Assert.True(condition: (loaded == CliExit.Success), userMessage: $"exit {loaded}: {summary} {failure}");

        File.AppendAllText(
            contents: "\n// altered\n",
            path: Path.Combine(path1: relocated, path2: "image.hlsl")
        );

        var (altered, _, error) = await RunAsync("shaders", "pipeline", relocated, "--cache", cache);

        Assert.Equal(
            actual: altered,
            expected: CliExit.Refused
        );
        Assert.Contains(
            actualString: error,
            expectedSubstring: "SHADERPKG_FILE_PIN"
        );
    }
}
