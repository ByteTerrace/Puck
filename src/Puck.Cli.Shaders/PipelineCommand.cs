using System.CommandLine;
using System.Text.Json.Nodes;
using Puck.Shaders;

namespace Puck.Cli.Shaders;

/// <summary><c>puck shaders pipeline</c>: validates and compiles a complete pipeline without creating GPU resources, the
/// one door to a pipeline outside the build. Given a graph document or a one-off shader it compiles every pass for both
/// backends, and with <c>--output</c> writes its <c>puck.shader.package.v1</c> source-closure package through the same
/// loader and compiler as live pipelines; given a package directory it verifies and loads the package; with
/// <c>--inspect</c> it prints the execution plan and compiles nothing.</summary>
internal static class PipelineCommand {
    private const string Verb = "shaders pipeline";

    /// <summary>Maps a source load onto the shared exit codes: compiled is success, a document or pass that did not
    /// compile is a failure, and a missing tool or a source edited mid-load is a refusal.</summary>
    /// <param name="result">The outcome.</param>
    /// <returns>The exit code.</returns>
    public static int ExitCodeOf(ShaderPipelineLoadResult result) => result.Status switch {
        ShaderPipelineLoadStatus.Compiled => CliExit.Success,
        ShaderPipelineLoadStatus.Failed => CliExit.Failed,
        _ => CliExit.Refused,
    };
    /// <summary>Maps a package outcome onto the shared exit codes: compiled is success, a pass that did not compile is a
    /// failure, and a refusal, a missing tool, or a source edited mid-read is a refusal.</summary>
    /// <param name="result">The outcome.</param>
    /// <returns>The exit code.</returns>
    public static int ExitCodeOf(ShaderPackageResult result) => result.Status switch {
        ShaderPipelineLoadStatus.Compiled => CliExit.Success,
        ShaderPipelineLoadStatus.Failed when (result.Code is null) => CliExit.Failed,
        _ => CliExit.Refused,
    };
    // Writes a package outcome: one JSON object on standard output with `json`, otherwise the summary on standard output
    // or the reason on standard error.
    private static void Report(string package, ShaderPackageResult result, bool json) {
        var path = CliPaths.ToDisplay(fullPath: Path.GetFullPath(path: package));

        if (json) {
            Console.Out.WriteLine(value: new JsonObject {
                ["status"] = result.Status.ToString(),
                ["package"] = path,
                ["code"] = result.Code,
                ["name"] = result.Manifest?.Name,
                ["files"] = result.Manifest?.Files.Count,
                ["passes"] = result.Manifest?.Passes.Count,
                ["message"] = result.Message,
            }.ToJsonString());

            return;
        }

        if (result.Status == ShaderPipelineLoadStatus.Compiled) {
            Console.Out.WriteLine(value: $"{Verb}: {path}: {result.Message}");
        } else {
            Console.Error.WriteLine(value: $"puck {Verb}: {path}: {result.Message.ReplaceLineEndings(replacementText: " ")}");
        }
    }
    // Writes a compile outcome: one JSON object on standard output with `json`, otherwise its message on standard output
    // when it compiled and on standard error when it did not.
    private static void Report(string source, ShaderPipelineLoadResult result, bool json) {
        if (json) {
            Console.Out.WriteLine(value: new JsonObject {
                ["status"] = result.Status.ToString(),
                ["source"] = CliPaths.ToDisplay(fullPath: source),
                ["message"] = result.Message,
            }.ToJsonString());

            return;
        }
        ((result.Pipeline is null) ? Console.Error : Console.Out).WriteLine(value: result.Message);
    }
    private static void PrintPlan(string name, string path) {
        var plan = RenderGraphCompiler.ShaderPasses.Compile(definition: ShaderPipelineLoader.ReadDefinition(
            name: name,
            path: path
        )).Pipeline;

        Console.WriteLine(value: $"{plan.Definition.Name}: {plan.Passes.Count} passes, {plan.Resources.Count} resources");
        foreach (var pass in plan.Passes) {
            Console.WriteLine(value: $"  {pass.Name}: {pass.Kind}; inputs={string.Join(
                separator: ",",
                values: pass.Inputs.Select(selector: input => (input.Name + (input.PreviousFrame
                ? "@previous"
                : string.Empty)))
            )}; outputs={string.Join(
                separator: ",",
                values: pass.Outputs.Select(selector: output => output.Name)
            )}");
        }
        foreach (var output in plan.Outputs) { Console.WriteLine(value: $"  output {output}"); }
    }
    private static async Task<int> RunAsync(string source, bool inspect, string? output, string? root, bool json, string? toolchain, string? cache, CancellationToken cancellationToken) {
        var path = Path.GetFullPath(path: source);
        var package = ShaderPackager.IsPackage(path: path);

        if (!package && !File.Exists(path: path)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: "no such file or package directory.");
        }
        if (string.Equals(a: Path.GetFileName(path: path), b: ShaderPackageManifest.FileName, comparisonType: StringComparison.OrdinalIgnoreCase)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: "a package is named by its directory, not its manifest.");
        }
        if (package && (output is not null)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: "is already a package; --output packages a graph document or a one-off shader.");
        }

        try {
            var compiler = new ShaderCompiler(cacheDirectory: (cache ?? ShaderCompiler.DefaultCacheDirectory), toolchainDirectory: toolchain);

            if (output is not null) {
                var packaged = await new ShaderPackager(compiler: compiler).BuildAsync(cancellationToken: cancellationToken, output: output, root: root, source: path).ConfigureAwait(continueOnCapturedContext: false);

                Report(json: json, package: output, result: packaged);

                return ExitCodeOf(result: packaged);
            }
            if (package && !inspect) {
                var loaded = await new ShaderPackager(compiler: compiler).LoadAsync(cancellationToken: cancellationToken, package: path).ConfigureAwait(continueOnCapturedContext: false);

                Report(json: json, package: path, result: loaded);

                return ExitCodeOf(result: loaded);
            }

            var name = Path.GetFileNameWithoutExtension(path: path);

            if (package) {
                var manifest = ShaderPackager.Open(package: path);

                name = manifest.Name;
                path = Path.GetFullPath(path: Path.Combine(path1: path, path2: manifest.Document));
            }
            if (inspect) {
                PrintPlan(name: name, path: path);

                return CliExit.Success;
            }

            var compiled = new ShaderPipelineLoader(compiler: compiler).Load(cancellationToken: cancellationToken, name: name, path: path);

            Report(json: json, result: compiled, source: path);

            return ExitCodeOf(result: compiled);
        } catch (Exception exception) when ((exception is System.Text.Json.JsonException or InvalidDataException or ShaderPipelineCompilationException)) {
            // The document itself is what was checked, as a pass that does not compile is.
            Console.Error.WriteLine(value: $"puck {Verb}: {CliPaths.ToDisplay(fullPath: path)}: {exception.Message.ReplaceLineEndings(replacementText: " ")}");

            return CliExit.Failed;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or ShaderClosureRefusedException)) {
            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: exception.Message.ReplaceLineEndings(replacementText: " "));
        }
    }
    public static Command Create() {
        var source = new Argument<string>(name: "source") { Description = "Pipeline document, one-off shader source, or shader package directory." };
        var inspect = new Option<bool>("--inspect") { Description = "Validate and print the execution plan without compiling shaders." };
        var output = CliOptions.Output(description: "Write the source's puck.shader.package.v1 package into this directory; replaced only once the new package is complete, and only when it is absent, empty, or already a package.");
        var root = new Option<string?>(name: "--root") { Description = "With --output, the directory every file of the closure must lie within and logical paths are relative to; defaults to the source's directory." };
        var json = CliOptions.Json(description: "Write the outcome as one JSON object (status, message, and for a package its name, files and passes) instead of text.");
        var toolchain = CompileShaderCommand.Toolchain();
        var cache = new Option<string?>("--cache") { Description = "Shader cache directory; defaults to the per-user shader cache the build shares." };
        var command = new Command(
            description: "Validate a connected pipeline and compile every pass for both GPU backends, or write or load its package.",
            name: "pipeline"
        ) { source, inspect, output, root, json, toolchain, cache };

        CliOptions.Exclusive(command, inspect, output);
        CliOptions.Exclusive(command, inspect, json);
        command.Validators.Add(item: result => {
            if ((result.GetResult(option: root) is { Implicit: false }) && (result.GetResult(option: output) is not { Implicit: false })) {
                result.AddError(errorMessage: "--root chooses a package's closure and requires --output.");
            }
        });
        command.Detail(detail: """
            A graph document or a one-off shader compiles every pass for both backends; with --output its
            source-closure package is written instead, through the same loader and compiler. A package directory is
            verified and loaded. --inspect prints the execution plan and compiles nothing.

            Exit codes: 0 compiled (and written or loaded); 1 a document or pass that did not compile; 2 a usage error,
            a missing source, a refused closure or output, or a missing tool.
            """);
        command.SetAction(action: (result, cancellationToken) => RunAsync(
            cache: result.GetValue(option: cache),
            cancellationToken: cancellationToken,
            inspect: result.GetValue(option: inspect),
            json: result.GetValue(option: json),
            output: result.GetValue(option: output),
            root: result.GetValue(option: root),
            source: result.GetRequiredValue(argument: source),
            toolchain: result.GetValue(option: toolchain)
        ));
        return command;
    }
}
