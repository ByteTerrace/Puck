using System.Globalization;
using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World;

/// <content>
/// <c>body.trace</c> reads a body's simulated motion state from the boot world's authority, one tick or a window of them.
/// </content>
internal sealed partial class PlayerCommandModule {
    private static readonly CommandForms BodyTraceForms = CommandForms.Of(verb: "body.trace", "[body] [file] [ticks]");

    private CommandResult TraceHandler(CommandContext context, WireArgs args) {
        if (args.Count > 3) {
            return BodyTraceForms.Refuse();
        }
        if (args.Count == 3) {
            // A window: one read per tick for the next `ticks` ticks of the boot world, armed through the tick script
            // so each lands on its own tick however the line arrived, as body.bones arms its own.
            if (!int.TryParse(s: args[2].ToString(), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var ticks) || (ticks < 1) || (ticks > MaxBonesTicks)) {
                return CommandResult.Error(output: $"[body.trace: ticks must be an integer 1..{MaxBonesTicks}]");
            }
            if (tickScript is null) {
                return CommandResult.Error(output: "[body.trace: this World arms no tick script, so it reads one tick at a time]");
            }

            var first = (tickScript.CompletedTick + 1UL);
            var read = $"body.trace {args[0]} {args[1]}";
            var refusal = tickScript.Arm(lines: [.. Enumerable.Range(start: 0, count: ticks).Select(selector: offset => ((first + ((ulong)offset)), read))]);

            return ((refusal is null)
                ? new CommandResult(Output: $"[body.trace: armed {ticks} read(s), ticks {first}..{(first + ((ulong)ticks) - 1UL)}: {read}]")
                : CommandResult.Error(output: $"[body.trace: {refusal}]"));
        }

        var (player, index, error) = ResolveTarget(args: in args, requiredCount: 0, verb: "body.trace");

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        // The completion fires inline over loopback, so the answer is settled before this call returns.
        var answer = default(QueryAnswer?);

        m_link.Query(principal: context.Principal, query: new WorldQuery.PlayerTrace(Index: index), completion: completed => answer = completed);

        if ((answer is not { Refused: false } line)) {
            return CommandResult.Error(output: (answer?.Text ?? "[body.trace: the authority did not answer]"));
        }
        if (args.Count < 2) {
            return new CommandResult(Output: line.Text.TrimEnd());
        }

        var path = args[1].ToString();

        try {
            File.AppendAllText(path: path, contents: line.Text);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)) {
            return CommandResult.Error(output: $"[body.trace: {exception.Message.ReplaceLineEndings(replacementText: " ")}]");
        }

        return new CommandResult(Output: $"[body.trace: body:{index} appended to '{path}']");
    }
}
