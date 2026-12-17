using Puck.World.Server;

namespace Puck.World;

/// <summary>What this run withholds from the person or from the world, for as long as it runs: an account another engine
/// holds, so nothing done to a character is kept, and a network listener the world asked for that no one allowed. Each is
/// a sentence that says what to do about it. The one list is what standard error, the window, <c>world.status</c> and the
/// control attachment all state, so no surface knows something another leaves out.</summary>
/// <param name="account">The account this run opened.</param>
/// <param name="settings">The resolved host settings.</param>
internal sealed class WorldHostNotices(WorldOwnedWorlds account, WorldHostSettings settings) {
    /// <summary>What a window's title carries while the account is read-only, beside the world's own title.</summary>
    public const string ReadOnlyTitle = "read-only account: characters are not saved";

    /// <summary>Gets the sentence about a read-only account, or <see langword="null"/> when this run saves characters.</summary>
    public string? Account { get; } = (account.ReadOnly
        ? $"[identity: this account is read-only here: {account.ReadOnlyReason}, so nothing that happens to a character in this run is saved; close the other one and start this one again to keep what you do]"
        : null);
    /// <summary>Gets every notice, the one about the person's own progress last, where a surface showing one at a time
    /// leaves it standing.</summary>
    public IReadOnlyList<string> Lines => [.. new[] { settings.ListenWithheld, Account }.OfType<string>()];

    /// <summary>Returns a window's title, carrying <see cref="ReadOnlyTitle"/> while the account is read-only: a toast
    /// passes, and the title is there for as long as the window is.</summary>
    /// <param name="title">The world's own title.</param>
    /// <returns>The title the window shows.</returns>
    public string TitleOf(string title) => ((Account is null) ? title : $"{title} ({ReadOnlyTitle})");
}
