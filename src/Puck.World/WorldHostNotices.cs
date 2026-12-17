using Puck.Abstractions;
using Puck.Overlays;
using Puck.World.Server;

namespace Puck.World;

/// <summary>What this run withholds from the person or from the world, for as long as it runs: an account another engine
/// holds, a network listener or live images the world asked for that no one allowed. Each is
/// a sentence that says what to do about it, short enough that a toast shows it whole
/// (<see cref="ToastWriter.MaxMessageLines"/> lines). The one list is what standard error, the window, <c>world.status</c> and the
/// control attachment all state, so no surface knows something another leaves out.</summary>
/// <param name="account">The account this run opened.</param>
/// <param name="settings">The resolved host settings.</param>
/// <param name="liveCapture">The live images allowed by the launch options.</param>
/// <param name="screens">The screens declared at startup.</param>
public sealed class WorldHostNotices(WorldOwnedWorlds account, WorldHostSettings settings, WorldFolderTrust.LiveCapture liveCapture, IReadOnlyList<WorldScreen> screens) {
    private bool m_raised;

    /// <summary>What a window's title carries while the account is read-only, beside the world's own title.</summary>
    public const string ReadOnlyTitle = "read-only account: characters are not saved";

    /// <summary>Gets the sentence about a read-only account, or <see langword="null"/> when this run saves characters.</summary>
    public string? Account { get; } = (account.ReadOnly
        ? $"[identity: your character is not being saved: {account.ReadOnlyReason}]"
        : null);
    /// <summary>Gets every notice, the one about the person's own progress last, where a surface showing one at a time
    /// leaves it standing.</summary>
    public IReadOnlyList<string> Lines => [.. new[] { settings.ListenWithheld, m_camera, m_desktop, Account }.OfType<string>()];

    private readonly string? m_camera = ScreenNotice(screens: screens, producer: WorldImageProducerSettings.CameraId, refusal: liveCapture.CameraRefusal);
    private readonly string? m_desktop = ScreenNotice(screens: screens, producer: WorldImageProducerSettings.CaptureId, refusal: liveCapture.DesktopRefusal);

    private static string? ScreenNotice(IReadOnlyList<WorldScreen> screens, string producer, string? refusal) =>
        (((refusal is not null) && screens.Any(predicate: screen =>
            ((screen.Source is WorldScreenSource.Producer source) && (source.Id == producer))))
            ? $"[screen.source: {refusal}]"
            : null);

    /// <summary>Raises each notice as a toast, once, on the first call that finds the world on screen. A toast is held for
    /// seconds of presented time, which a starting window spends on frames that show nothing yet. Call it on the host pump
    /// each frame.</summary>
    /// <param name="toasts">The toast store.</param>
    /// <param name="readiness">The engine's readiness, or <see langword="null"/> for a run that draws nothing, whose toast
    /// is only ever read back.</param>
    public void Raise(OverlayToastStore toasts, IWorldEngineReadiness? readiness) {
        ArgumentNullException.ThrowIfNull(argument: toasts);

        if (m_raised || (readiness is { IsReady: false })) { return; }
        m_raised = true;
        foreach (var notice in Lines) { toasts.Publish(isError: true, message: notice); }
    }
    /// <summary>Returns a window's title, carrying <see cref="ReadOnlyTitle"/> while the account is read-only: a toast
    /// passes, and the title is there for as long as the window is.</summary>
    /// <param name="title">The world's own title.</param>
    /// <returns>The title the window shows.</returns>
    public string TitleOf(string title) => ((Account is null) ? title : $"{ReadOnlyTitle} — {title}");
}
