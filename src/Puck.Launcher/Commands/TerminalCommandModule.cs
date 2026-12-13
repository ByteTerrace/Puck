using Puck.Commands;
using Puck.Hosting;

namespace Puck.Launcher.Commands;

/// <summary>The terminal's own engine-agnostic command surface: <c>quit</c> drives the baton and <c>console</c>
/// controls the invoking seat's terminal tape. Engine-specific verbs are contributed by the developer's own
/// <see cref="ICommandModule"/>s; the registry composes them all.</summary>
internal sealed class TerminalCommandModule(
    ITerminalControl terminal,
    IConsoleSessions? consoles = null
) : ICommandModule {
    // ConsoleForms' second form, the administrative console's.
    private const int AdministrativeForm = 1;
    private static readonly CommandForms ConsoleForms = CommandForms.Of(TerminalCommandNames.Console, "[on|off]", "[on|off] <player>");

    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            description: $"Shows or hides a terminal console: {ConsoleForms.Spelling}. A seat uses the first form; the administrative console uses the second, naming the player.",
            forms: ConsoleForms,
            handler: (context, args) => {
                if (consoles is null) {
                    return CommandResult.Error(output: "[console: no local console sessions are available]");
                }

                if (consoles.Count == 0) {
                    return CommandResult.Error(output: "[console: no local console sessions are available]");
                }

                int slot;
                var stateArguments = 0;

                if (context.Principal.Kind == PrincipalKind.Seat) {
                    if (args.Count > 1) {
                        return ConsoleForms.Refuse(args: in args);
                    }

                    slot = context.Slot;
                    stateArguments = args.Count;
                } else if (context.Principal.Kind == PrincipalKind.Console) {
                    // The administrative console always names the player, so the seat's form is never the one it missed.
                    if (
                        (args.Count < 1) ||
                        (args.Count > 2) ||
                        ((args.Count == 1) && (args.Is(
                            index: 0,
                            value: "on"
                        ) || args.Is(
                            index: 0,
                            value: "off"
                        )))
                    ) {
                        return ConsoleForms.RefuseForm(index: AdministrativeForm);
                    }

                    var playerArgument = (args.Count - 1);

                    if (
                        !args.TryInt(
                        index: playerArgument,
                        value: out var player
                    ) ||
                        (player < 1) ||
                        (player > consoles.Count)
                    ) {
                        return CommandResult.Error(output: $"[console: player must be 1..{consoles.Count}]");
                    }

                    slot = (player - 1);
                    stateArguments = playerArgument;
                } else {
                    return CommandResult.Error(output: $"[console: {context.Principal.Describe()} cannot control a local console session]");
                }

                bool? requested;

                if (stateArguments == 0) {
                    requested = null;
                } else if (args.Is(
                    index: 0,
                    value: "on"
                )) {
                    requested = true;
                } else if (args.Is(
                    index: 0,
                    value: "off"
                )) {
                    requested = false;
                } else {
                    return CommandResult.Error(output: $"[console: unknown state '{args[0].ToString()}' — on|off, or no argument to toggle]");
                }

                if (!consoles.TrySetVisible(
                    resolved: out var resolved,
                    slot: slot,
                    visible: requested
                )) {
                    return CommandResult.Error(output: $"[console: seat {(slot + 1)} has no local console session]");
                }

                return new CommandResult(Output: $"[console: seat={(slot + 1)} {(resolved
                    ? "on"
                    : "off")}]");
            },
            inputScope: CommandInputScope.FocusExempt,
            name: TerminalCommandNames.Console
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            // Unbindable: ending the host process belongs to whoever runs the host, never to a document, so neither a
            // binding row nor an authored command (which calls only what a binding may name) reaches it.
            bindability: CommandBindability.Unbindable,
            description: "Ends the session once the work queued ahead of it in the same session has run — every earlier line, its pending mutations, and any world.wait — and exits the host without taking another step. A host holding its tick for a frame that has not rendered takes the step a pending mutation waits on rather than hold the quit behind it.",
            handler: _ => {
                terminal.RequestExit();
                return new CommandResult(Output: "[quit: exiting]");
            },
            name: "quit",
            valueKind: CommandValueKind.Digital
        ) with { EndsHost = true };
    }
}
