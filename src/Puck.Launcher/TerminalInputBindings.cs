using Puck.Commands;

namespace Puck.Launcher;

/// <summary>The terminal-owned physical command plane, independent of any game's active binding page.</summary>
public sealed class TerminalInputBindings(Func<int, string?> sourceForSeat) : IAlwaysActiveInputBindings {
    private static readonly CommandBinding[] ConsoleBindings = [new(
            Command: TerminalCommandNames.Console,
            ActivateOn: CommandPhase.Started
        )];

    /// <inheritdoc/>
    public IReadOnlyList<CommandBinding>? Resolve(int slot, string source) =>
        ((string.Equals(source, sourceForSeat(slot), StringComparison.OrdinalIgnoreCase))
            ? ConsoleBindings
            : null
        );
}
