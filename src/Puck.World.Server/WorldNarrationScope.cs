using Puck.Abstractions;

namespace Puck.World.Server;

/// <summary>
/// The row label ambient for engine narration written to <see cref="Console.Out"/>/<see cref="Console.Error"/>
/// while it is set — the desktop leaves it unset for every write, and installs no reader; a host running several
/// rows sets it around each row's own work and installs a writer that tags every line by the scope active when it
/// was written.
/// </summary>
public static class WorldNarrationScope {
    private static readonly AsyncLocal<string?> CurrentValue = new();

    /// <summary>Gets or sets the row label ambient on the current logical call context, or <see langword="null"/>
    /// outside any row's own work.</summary>
    public static string? Current {
        get => CurrentValue.Value;
        set => CurrentValue.Value = value;
    }

    // An active label flows to any asynchronous narration the row starts. Hosts with no tagged
    // writer leave the logical call context alone, even when a wave spans many rows.
    internal static AmbientScope<string?> Enter(string? name) =>
        name is null ? default : AmbientScope<string?>.Enter(CurrentValue, name);
}
