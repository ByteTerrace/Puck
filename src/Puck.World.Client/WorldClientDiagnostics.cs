using Puck.Abstractions;
using Puck.Commands;

namespace Puck.World.Client;

/// <summary>
/// One line the presentation client reports about what it refused, dropped or could not show: the channel that names
/// the subsystem (<c>player.join</c>, <c>player.bindings</c>, <c>world.presentation-field</c>) and the text.
/// </summary>
/// <param name="Channel">The subsystem's tag, which opens the line and is the category <c>host.log</c> filters on.</param>
/// <param name="Text">The line's text, without the channel.</param>
public readonly record struct WorldClientDiagnostic(string Channel, string Text) {
    /// <summary>Gets the line as the console and <c>host.log</c> read it: <c>[channel: text]</c>.</summary>
    public string Line => $"[{Channel}: {Text}]";

    /// <summary>Reads a diagnostic back from a line another project framed itself, as <see cref="Line"/> spells it.</summary>
    /// <param name="line">The framed line, <c>[channel: text]</c>.</param>
    /// <returns>The diagnostic; a line that is not framed that way has the channel <c>client</c> and the whole line as its
    /// text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is <see langword="null"/>.</exception>
    public static WorldClientDiagnostic FromLine(string line) {
        ArgumentNullException.ThrowIfNull(argument: line);

        var separator = line.IndexOf(value: ": ", comparisonType: StringComparison.Ordinal);

        return ((line.StartsWith(value: '[') && line.EndsWith(value: ']') && (separator > 1))
            ? new WorldClientDiagnostic(Channel: line[1..separator], Text: line[(separator + 2)..^1])
            : new WorldClientDiagnostic(Channel: "client", Text: line));
    }
}

/// <summary>Frames the presentation client's diagnostics as console records and sends them to the engine sink.</summary>
public static class WorldClientDiagnostics {
    private static readonly TextWriter Output = EngineDiagnostics.LineWriter(source: "Puck.World.Client");

    /// <summary>Reports one diagnostic to the sink in effect.</summary>
    /// <param name="channel">The subsystem's tag.</param>
    /// <param name="text">The line's text, without the channel.</param>
    public static void Report(string channel, string text) =>
        Report(diagnostic: new WorldClientDiagnostic(Channel: channel, Text: text));
    /// <summary>Reports one diagnostic to the sink in effect.</summary>
    /// <param name="diagnostic">The diagnostic.</param>
    public static void Report(WorldClientDiagnostic diagnostic) {
        if (EngineDiagnostics.For(source: "Puck.World.Client") is not null) {
            ConsoleRecord.Write(writer: Output, record: diagnostic.Line);
        }
    }
}
