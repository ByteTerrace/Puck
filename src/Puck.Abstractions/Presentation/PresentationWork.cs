using Puck.Abstractions.Counting;

namespace Puck.Abstractions.Presentation;

/// <summary>
/// A presenter's work counters, as one <see cref="IWorkCounterSource"/>. A backend's presenter owns one and records each
/// frame it skipped: submitted no GPU work for because the swapchain was not ready this tick (the backend retries on the
/// next). A skip is not an error. It also records each cleared frame it presented in place of a surface that had to
/// replace what the display shows (<see cref="RecordCleared"/>). A presenter that reads its display's frame statistics also records what the display
/// showed (<see cref="RecordDisplayed"/>): the presents it confirmed, the refreshes it showed no new frame on, and of
/// those the ones with a later frame already presented, which the GPU or the compositor finished late rather than the
/// host presenting late.
/// </summary>
/// <param name="name">The source's name, <c>presentation.&lt;backend&gt;</c>.</param>
public sealed class PresentationWork(string name) : IWorkCounterSource {
    private static readonly WorkKind[] Kinds = [
        new(name: "presentation.skipped", unit: "count", workClass: WorkClass.Pacing),
        new(name: "presentation.displayed", unit: "presents", workClass: WorkClass.Pacing),
        new(name: "presentation.repeated-refreshes", unit: "refreshes", workClass: WorkClass.Pacing),
        new(name: "presentation.repeated-with-frame-queued", unit: "refreshes", workClass: WorkClass.Pacing),
        new(name: "presentation.cleared", unit: "count", workClass: WorkClass.Pacing),
    ];

    private WorkCount m_cleared;
    private WorkCount m_skipped;
    private WorkCount m_displayed;
    private WorkCount m_repeated;
    private WorkCount m_repeatedQueued;

    /// <summary>Gets the kind counting presents a backend skipped: <c>presentation.skipped</c>.</summary>
    public static WorkKind Skipped =>
        Kinds[0];
    /// <summary>Gets the kind counting the presents the display confirmed showing: <c>presentation.displayed</c>.</summary>
    public static WorkKind Displayed =>
        Kinds[1];
    /// <summary>Gets the kind counting the refreshes the display showed no new frame on between two confirmed presents:
    /// <c>presentation.repeated-refreshes</c>, each a missed refresh a player sees as a stutter.</summary>
    public static WorkKind RepeatedRefreshes =>
        Kinds[2];
    /// <summary>Gets the kind counting the repeated refreshes behind a frame the host had already presented by then:
    /// <c>presentation.repeated-with-frame-queued</c>. The host was on time and the frame's GPU work or the compositor
    /// was late; the rest of <see cref="RepeatedRefreshes"/> the host presented late.</summary>
    public static WorkKind RepeatedWithFrameQueued =>
        Kinds[3];
    /// <summary>Gets the kind counting the cleared frames a presenter presented in place of a surface that replaces what
    /// is shown (<see cref="Surface.ReplacesShown"/>) but that it could not draw: <c>presentation.cleared</c>.</summary>
    public static WorkKind Cleared =>
        Kinds[4];
    /// <inheritdoc/>
    public string Name { get; } = WorkKind.RequireSourceName(
        name: name,
        paramName: nameof(name)
    );
    /// <inheritdoc/>
    public ReadOnlySpan<WorkKind> WorkKinds =>
        Kinds;

    /// <summary>Records one skipped present, from the presenter's single presenting thread.</summary>
    public void RecordSkip() =>
        m_skipped.Increment();
    /// <summary>Records one cleared frame presented in place of a surface, from the presenter's single presenting
    /// thread.</summary>
    public void RecordCleared() =>
        m_cleared.Increment();
    /// <summary>Records what the display showed since the previous record, from the presenter's single presenting
    /// thread.</summary>
    /// <param name="presents">The presents the display confirmed showing.</param>
    /// <param name="repeated">The refreshes it showed no new frame on meanwhile.</param>
    /// <param name="queued">Whether a later frame than the one shown was already presented when the repeats happened.</param>
    public void RecordDisplayed(long presents, long repeated, bool queued) {
        if (presents > 0L) { m_displayed.Add(amount: presents); }
        if (repeated <= 0L) { return; }
        m_repeated.Add(amount: repeated);
        if (queued) { m_repeatedQueued.Add(amount: repeated); }
    }
    /// <inheritdoc/>
    public bool TryRead(WorkKind kind, out long value) {
        value = (ReferenceEquals(objA: kind, objB: Kinds[0]) ? m_skipped.Value
            : ReferenceEquals(objA: kind, objB: Kinds[1]) ? m_displayed.Value
            : ReferenceEquals(objA: kind, objB: Kinds[2]) ? m_repeated.Value
            : ReferenceEquals(objA: kind, objB: Kinds[3]) ? m_repeatedQueued.Value
            : ReferenceEquals(objA: kind, objB: Kinds[4]) ? m_cleared.Value
            : -1L);
        if (value >= 0L) { return true; }
        value = 0L;
        return false;
    }
}
