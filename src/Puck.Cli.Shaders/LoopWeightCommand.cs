using System.CommandLine;
using System.Globalization;
using System.Text;
using Puck.Abstractions;
using Puck.Shaders;

namespace Puck.Cli.Shaders;

/// <summary><c>puck shaders loop-weight</c>: prints each DXIL container's or disassembly's loop-weighted size, per
/// function (<see cref="DxilLoopWeight"/>): its instruction count, its deepest loop nesting, how many instructions sit at
/// each depth, and the sum over its instructions of 2 raised to each one's depth. WARP's shader JIT does work that grows
/// with that sum, and quadratically past it (docs/upstream/warp-jit-quadratic.md), so a change to a large kernel's loop
/// structure reads here before any GPU runs it. A <c>.dxil</c> container is disassembled with the toolchain's
/// <c>dxc -dumpbin</c>; any other file is read as disassembly. Exit 0 measured, 2 a file that cannot be read or
/// disassembled.</summary>
public static class LoopWeightCommand {
    private const string Verb = "shaders loop-weight";

    /// <summary>Creates the verb.</summary>
    /// <returns>The command.</returns>
    public static Command Create() {
        var files = new Argument<string[]>(name: "files") { Arity = ArgumentArity.OneOrMore, Description = "DXIL containers (.dxil) or their LLVM disassembly." };
        var toolchain = CompileShaderCommand.Toolchain();
        var command = new Command(
            description: "Print each DXIL kernel's loop-weighted size.",
            name: "loop-weight"
        ) { files, toolchain };

        command.Detail(detail: """
            For every function a container defines: its instructions, its deepest loop nesting, how
            many instructions sit at each loop depth, and the sum over its instructions of 2 raised to
            each one's depth, the measure WARP's shader JIT grows with. A .dxil file is disassembled
            with dxc -dumpbin; any other file is read as LLVM disassembly (dxc -Fc). Exit 0 measured,
            2 a file that cannot be read or disassembled.
            """);

        command.SetAction(action: async (result, cancellationToken) => {
            foreach (var file in result.GetRequiredValue(argument: files)) {
                var path = Path.GetFullPath(path: file);
                string text;

                try {
                    if (path.EndsWith(value: ".dxil", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                        var dxc = new ShaderToolchain(directory: result.GetValue(option: toolchain)).Resolve(name: ShaderCompiler.DxcTool);
                        var run = await ChildProcess.RunAsync(
                            arguments: ["-dumpbin", path],
                            cancellationToken: cancellationToken,
                            fileName: dxc
                        );

                        if (run.ExitCode != 0) {
                            return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: $"dxc -dumpbin exited {run.ExitCode.ToString(provider: CultureInfo.InvariantCulture)}: {run.Stderr.Trim().ReplaceLineEndings(replacementText: " ")}");
                        }
                        text = run.Stdout;
                    } else {
                        text = await File.ReadAllTextAsync(cancellationToken: cancellationToken, path: path);
                    }
                } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ShaderToolMissingException)) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: exception.Message.ReplaceLineEndings(replacementText: " "));
                }

                IReadOnlyList<LoopWeight> weights;

                try {
                    weights = DxilLoopWeight.Measure(disassembly: text);
                } catch (InvalidDataException exception) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: exception.Message);
                }
                if (weights.Count == 0) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: path), why: "defines no function.");
                }
                foreach (var weight in weights) {
                    var line = new StringBuilder();

                    line.Append(provider: CultureInfo.InvariantCulture, handler: $"{CliPaths.ToDisplay(fullPath: path)} @{weight.Function}: instructions={weight.Instructions} blocks={weight.Blocks} loops={weight.Loops} max-depth={weight.MaximumDepth} weighted={weight.Weighted} by-depth=");
                    line.AppendJoin(separator: ',', values: weight.ByDepth);
                    Console.Out.WriteLine(value: line.ToString());
                }
            }

            return CliExit.Success;
        });

        return command;
    }
}
