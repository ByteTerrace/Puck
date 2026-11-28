using Puck.Abstractions.Documents;

namespace Puck.World;

/// <summary>One state of a <see cref="WorldSeatModeFamily"/>.</summary>
/// <param name="Name">The state's stable name — the token <c>player.mode &lt;family&gt; &lt;state&gt;</c> takes and the
/// value <c>WorldContextFamilies</c> context rows key on.</param>
/// <param name="Possess">Inhabited placements this state possesses, indexed by local seat slot. A missing
/// entry leaves that seat's route unchanged.</param>
/// <param name="Camera">Optional named view program selected by the state.</param>
public sealed record WorldSeatModeState(
    [property: DocumentText("a seat mode state token")] string Name,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)] IReadOnlyList<string>? Possess = null,
    [property: DocumentText("a camera program name")] string? Camera = null
) {
    /// <summary>Returns the placement this state assigns to a local seat slot.</summary>
    /// <param name="slot">The zero-based local seat slot.</param>
    /// <returns>The placement id, or null for an unassigned seat.</returns>
    public string? PlacementFor(int slot) => Possess is { } rows && (uint)slot < (uint)rows.Count ? rows[slot] : null;
}
/// <summary>An AUTHORED per-seat mode family — a document-declared name plus its admitted states.
/// <c>player.mode &lt;family&gt; &lt;state&gt; [seat]</c> flips a seat's published state within the family;
/// <c>Puck.World.WorldContextFamilies</c> context rows may then map a (family, state) pair to a binding group
/// exactly as a built-in family does.</summary>
/// <param name="Name">The family's stable name. Must not collide with a built-in family name (<c>roster</c>,
/// <c>engagement</c>, <c>layout</c>) or the reserved <c>state:</c> prefix.</param>
/// <param name="States">The family's non-empty, uniquely named admitted states.</param>
/// <param name="DefaultState">The state a seat publishes before any <c>player.mode</c> flip — one of
/// <see cref="States"/>.</param>
public sealed record WorldSeatModeFamily(
    [property: DocumentText("a seat mode family name")] string Name,
    IReadOnlyList<WorldSeatModeState> States,
    [property: DocumentText("a seat mode state token")] string DefaultState
) {
    private readonly IReadOnlyList<WorldSeatModeState> m_states = (States ?? []);

    /// <summary>Gets the family's admitted states. The absence-coalesce lives in the accessor for the same reason
    /// <see cref="WorldHudPanel.Elements"/>'s does.</summary>
    public IReadOnlyList<WorldSeatModeState> States {
        get => m_states;
        init => m_states = (value ?? []);
    }
}
