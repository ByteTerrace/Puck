using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.World;

/// <summary>
/// A state row's federated import: the row holds another world's published value, the value of a row that world
/// discloses to this one, and only that world writes it. The world it follows is a global destination this document
/// declares; its authority observes that world as a session and adopts the delivered value at a tick boundary, as an
/// ordinary state write its tape records, whenever this row no longer reads what the followed row reads. One value
/// has one writer, the authority that owns it. Rules can read the adopted value on either authority.
/// </summary>
/// <remarks>
/// <para>The leader is the destination this row names, the follower's author's choice: never a world that merely links
/// the follower, which would let any linking world move a value every reader of the follower shares. A follow reads its
/// leader while something runs it and starts none unless the destination's row starts for reads
/// (<see cref="WorldDestination.Starts"/>); while no leader runs, the row holds the line it last adopted, or its
/// authored one.</para>
/// <para>The row reads exactly what its leader's row reads at every tick, between adoptions as at them: an adoption
/// carries the leader's whole line, its advance and envelope into this row's declaration and its base and epoch onto
/// this authority's engine ticks, so a leader that advances (a day) is adopted once and read alike until it is
/// written or its rate changes, whatever advance this row authored. The authored advance moves the row only until the
/// first adoption. A leader moved by a trait a followed row cannot take (a cycle, an easing, a clock nested on another
/// of the leader's rows) is adopted as a still value at each tick it moves. A world that wants its own pace on the
/// leader's clock nests a clock of its own on this row (<c>StateAdvance.By</c>).</para>
/// <para>Every outside write of a followed row is refused by name (<see cref="RefuseWrite"/>): a console, a seat, an
/// addon or a submitted operation writes the leader instead. A rule writing it is not refused yet; the next adoption
/// restores the leader's value.</para>
/// <para>A followed row is a slot row of kind <c>Fixed</c>, <c>Int</c> or <c>Bool</c>; the leader's row must be the same
/// kind, and a delivered row of another kind, or one the leader does not disclose, is not adopted (the authority
/// narrates it once).</para>
/// </remarks>
/// <param name="Destination">The global destination whose world this row follows.</param>
/// <param name="Row">The row of that world this row holds. Absent is this row's own name.</param>
/// <param name="DelaySeconds">How long the leader's value takes to arrive: the row reads what the leader's row read
/// this long ago, each of the leader's writes arriving in order that long after this authority observed it. An
/// author derives it from the distance between the two worlds over the speed the influence travels at. Zero, the
/// default, adopts the leader's value at the next tick boundary. Until the first value arrives the row keeps its
/// authored one. The values in flight are not checkpointed: a restored authority delays again from its first new
/// observation, which is never earlier than the delay allows.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldStateFollow(
    [property: DocumentText("a destination name")] string Destination,
    [property: DocumentText("a state row of the followed world")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Row = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] decimal DelaySeconds = 0m
) {
    /// <summary>Returns the followed world's row a row holds: <see cref="Row"/>, or the row's own name.</summary>
    /// <param name="row">The following row's own name.</param>
    /// <returns>The leader's row name.</returns>
    public string LeaderRow(string row) => (Row ?? row);

    /// <summary>Returns the refusal every outside write of a followed row answers.</summary>
    /// <param name="row">The followed row.</param>
    /// <returns>The refusal text.</returns>
    public static string RefuseWrite(WorldStateRow row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        var follow = row.Follows!;

        return $"state row '{row.Name.Value}' follows row '{follow.LeaderRow(row: row.Name.Value)}' of destination '{follow.Destination}' — write it there; its authority owns it";
    }
}
