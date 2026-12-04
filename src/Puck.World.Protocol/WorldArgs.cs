using Puck.Commands;

namespace Puck.World;

/// <summary>
/// Shared player-index parsing for the world verbs: the trailing (or positional) integer index the drive-a-player and
/// roster-management verbs constrain to <c>[min, max]</c>. A local index-in-range convenience over
/// <see cref="WireArgs"/>. Also owns the trailing
/// <c>instance:&lt;name&gt;</c> token grammar — see <see cref="InstanceTokenPrefix"/>. The bracket-splice echo
/// surgery every instance-addressed verb shares lives in
/// <see cref="Puck.Commands.CommandEcho.SpliceTag(string, string, string)"/>.
/// </summary>
public static class WorldArgs {
    /// <summary>Whether <paramref name="token"/> opens with <see cref="InstanceTokenPrefix"/> — the test every
    /// instance-addressed verb uses to decide whether a positional slot is the trailing instance token before
    /// parsing it further.</summary>
    /// <param name="token">The candidate token.</param>
    /// <returns>Whether the token carries the reserved prefix.</returns>
    public static bool IsInstanceToken(ReadOnlySpan<char> token) => token.StartsWith(
        comparisonType: StringComparison.OrdinalIgnoreCase,
        value: InstanceTokenPrefix
    );
    /// <summary>Parses an integer index token at <paramref name="at"/> constrained to <c>[min, max]</c>, straight from
    /// its span. When <paramref name="fallback"/> is non-<see langword="null"/> the token is optional: an absent token
    /// yields the fallback (and <see langword="true"/>); when it is <see langword="null"/> an absent token fails. A
    /// present token that does not parse or falls outside the range always fails.</summary>
    /// <param name="args">The wire arguments.</param>
    /// <param name="at">The token position the index is expected at.</param>
    /// <param name="min">The inclusive lower bound.</param>
    /// <param name="max">The inclusive upper bound.</param>
    /// <param name="fallback">The default when the token is absent, or <see langword="null"/> to require it.</param>
    /// <param name="value">The parsed (or fallback) value; <c>0</c> on failure.</param>
    /// <param name="count">The tokens the verb reads as positional values, when a trailing option token (such as
    /// <c>body.engage</c>'s <c>capture:on</c>) has been read off the end, or <see langword="null"/> for every token.</param>
    /// <returns>Whether a valid index (or the fallback) was resolved.</returns>
    public static bool TryParseIndex(in WireArgs args, int at, int min, int max, int? fallback, out int value, int? count = null) {
        if ((count ?? args.Count) <= at) {
            value = (fallback ?? 0);

            return fallback.HasValue;
        }

        return (
            args.TryInt(
            index: at,
            value: out value
        ) &&
            (value >= min) &&
            (value <= max)
        );
    }
    /// <summary>Parses the name out of a token already confirmed by <see cref="IsInstanceToken"/>: decodes the echo's
    /// escapes (see the remarks), refuses an empty name, and refuses the literal boot-instance name as redundant
    /// addressing (the boot world is already the default — omit the token to address it). Does not check whether a
    /// running instance answers to the resolved name: the console resolves it through
    /// <c>IWorldConsoleAuthority.TryResolveNamed</c>, inside <c>WorldConsoleAuthorityExtensions.TryResolveInstanceToken</c>,
    /// the one parse every console verb shares.</summary>
    /// <param name="token">The token, prefix included.</param>
    /// <param name="verb">The verb name the refusal text is scoped to.</param>
    /// <param name="name">The parsed instance name on success.</param>
    /// <param name="error">The refusal, on failure.</param>
    /// <returns>Whether a candidate name was parsed.</returns>
    /// <remarks>This is the READ side of the tag every instance-addressed echo writes with
    /// <see cref="Puck.Commands.CommandEcho.SpliceTag(string, string, string)"/>, and the tag exists to be copied off
    /// an echo and handed straight back. By the time the token arrives, System.CommandLine's splitter has removed the
    /// value's surrounding quotes and left its escapes alone — that splitter knows nothing else — so the name is
    /// finished here with <see cref="Puck.Commands.CommandEcho.Unescape(string)"/>. Without it a world named
    /// <c>C:\my games</c> came back with its backslash doubled and one named <c>say "hi"</c> came back with both quotes
    /// replaced by backslashes, which is to say the round trip the tag promises did not hold for either.</remarks>
    public static bool TryParseInstanceName(ReadOnlySpan<char> token, string verb, out string name, out CommandResult? error) {
        var candidate = CommandEcho.Unescape(value: token[InstanceTokenPrefix.Length..].ToString());

        if (string.IsNullOrWhiteSpace(value: candidate)) {
            name = string.Empty;
            error = CommandResult.Error(output: $"[{verb}: instance: must name a running instance — see world.instance.status]");

            return false;
        }

        if (WorldDefinitionLoader.IsBootInstance(name: candidate)) {
            name = string.Empty;
            error = CommandResult.Error(output: $"[{verb}: '{WorldDefinitionLoader.BootInstanceName}' is the world this process booted with — omit instance: to address it]");

            return false;
        }

        name = candidate;
        error = null;

        return true;
    }

    /// <summary>Tags a bracketed echo with the running instance that answered it: <c> instance:&lt;name&gt;</c> spliced
    /// just inside its closing bracket (<see cref="CommandEcho.SpliceTag(string, string, string)"/>), the token a script
    /// copies back to address the same instance. The boot instance's echo, and an echo for no instance, are returned
    /// unchanged.</summary>
    /// <param name="text">The bracketed echo.</param>
    /// <param name="instance">The answering instance's name, or <see langword="null"/> for none.</param>
    /// <returns>The tagged echo, or <paramref name="text"/> unchanged.</returns>
    public static string TagInstance(string text, string? instance) => (((instance is null) || WorldDefinitionLoader.IsBootInstance(name: instance) || string.IsNullOrEmpty(value: text))
        ? text
        : CommandEcho.SpliceTag(prefix: InstanceTokenPrefix, text: text, value: instance));
    /// <summary>The reserved trailing-token prefix every instance-addressed verb shares (case-insensitive match): the
    /// one a schedule row names its world with.</summary>
    public const string InstanceTokenPrefix = WorldScheduleCommands.WorldTokenPrefix;
}
