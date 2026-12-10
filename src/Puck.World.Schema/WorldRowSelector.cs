using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;

namespace Puck.World;

/// <summary>A per-body row selector inside a <see cref="WorldRowAssignment"/>: each body's own value of a
/// <c>state.body</c> counter picks the row the case for that value names. A body whose register holds a value no case
/// of any selector names keeps the row the assignment's sequence gives it. The register is body state, so the choice is
/// the body's and goes where the body goes: a kit action or a rule's <c>setBodyState</c> moves the row, a replay moves
/// it at the same tick, a checkpoint restores it with the register, and a crossing to another world carries the
/// register with the body (a destination declaring the same register under the same kind selects by the carried value).
/// The look assignment's selectors change only what a body wears; the kit assignment's selectors change how it moves
/// and what it collides as, so a collider change is its own authored mapping and a look never changes a kit.
/// <para>A selector can also be guarded by an avatar claim (<see cref="Avatar"/>): it then reads only the bodies whose
/// seated identity claims that avatar, so the rows an installed avatar module brings select its wearers and nobody else
/// (<see cref="WorldAvatarInstall"/>). Such a selector may carry an <see cref="Otherwise"/> row, which a wearer whose
/// register names no case takes, and may then name no register at all.</para>
/// <para>A look selector may name the set of looks it switches its bodies among (<see cref="Resident"/>): a body wearing
/// one of them keeps every other one's creation planned and baked beside the one it wears, so a switch within the set
/// composes and bakes nothing. A body wearing no look of any such set holds only the creation it wears, and a switch
/// to another look registers and bakes the new creation when it happens, the body drawn in its old one until the new
/// one's meshes land.</para></summary>
/// <param name="Name">The selector's name, unique within its assignment: the key a document importing another refines
/// or drops this selector by.</param>
/// <param name="BodyState">The <c>state.body</c> counter whose value selects, or empty for an avatar-guarded selector
/// that gives its <paramref name="Otherwise"/> row alone.</param>
/// <param name="Cases">The value-to-row mapping, each value at most once.</param>
/// <param name="Avatar">The content key of the avatar module whose wearers this selector reads
/// (<see cref="WorldIdentity.Avatar"/>), or <see langword="null"/> for a selector every body reads.</param>
/// <param name="Otherwise">The row a body the guard admits takes when its register names no case, or
/// <see langword="null"/> for none; only an avatar-guarded selector carries one.</param>
/// <param name="Resident">The looks this selector switches its bodies among that a body wearing any one of them keeps
/// resident, each named once: usually its cases' rows and the row a body wears while its register names no case. Only
/// a look selector carries one, and <see langword="null"/> (the default) keeps nothing resident.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldRowSelector(
    [property: DocumentText("a row selector's name")] string Name,
    [property: DocumentText("a per-body slot name")] string BodyState,
    IReadOnlyList<WorldRowSelectorCase> Cases,
    [property: DocumentText("an avatar module's content key")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Avatar = null,
    [property: DocumentText("a kit or look row name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Otherwise = null,
    [property: DocumentText("a look row name")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Resident = null
) {
    /// <summary>Returns the row the first selector that applies to the body picks: the one reading every caller of an
    /// assignment's selectors shares, so the server's selection, its preview of a replacement document and a work price
    /// agree on which selector wins. A selector guarded by an avatar the body does not claim is passed over; one that
    /// applies picks the row the case for its register's value names, else its <see cref="Otherwise"/> row.</summary>
    /// <typeparam name="TRegisters">The register reader's type, a struct so a per-body read allocates nothing.</typeparam>
    /// <param name="selectors">The selectors, in the order they are read.</param>
    /// <param name="registers">The reader of each selector's register and of the body's avatar claim.</param>
    /// <returns>The row name, or <see langword="null"/> when no selector picks one. A register holding a fraction
    /// matches no case.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="selectors"/> is <see langword="null"/>.</exception>
    public static string? Match<TRegisters>(IReadOnlyList<WorldRowSelector> selectors, in TRegisters registers) where TRegisters : struct, IRegisters {
        ArgumentNullException.ThrowIfNull(argument: selectors);

        for (var index = 0; (index < selectors.Count); index++) {
            var selector = selectors[index];

            if ((selector.Avatar is { } avatar) && !string.Equals(a: registers.Claim, b: avatar, comparisonType: StringComparison.Ordinal)) {
                continue;
            }
            if (registers.TryRead(selector: index, raw: out var raw) && (WorldRegisterCases.Find(cases: selector.Cases, raw: raw) is var found and >= 0)) {
                return selector.Cases[found].Row;
            }
            if (selector.Otherwise is { } otherwise) {
                return otherwise;
            }
        }

        return null;
    }

    /// <summary>Reads the registers an assignment's selectors name, for <see cref="Match{TRegisters}"/>.</summary>
    public interface IRegisters {
        /// <summary>Reads one selector's register.</summary>
        /// <param name="selector">The selector's place in its assignment.</param>
        /// <param name="raw">The register's value as raw Q48.16 bits.</param>
        /// <returns><see langword="false"/> when the register cannot be read (undeclared, or not a counter), which
        /// passes the selector's cases over.</returns>
        bool TryRead(int selector, out long raw);
        /// <summary>Gets the content key of the avatar module the body's seated identity claims, or
        /// <see langword="null"/> when it claims none.</summary>
        string? Claim { get; }
    }
}
/// <summary>One case of a <see cref="WorldRowSelector"/>: the row a body's register value selects.</summary>
/// <param name="Value">The register value, a whole number; a counter holding a fraction matches no case.</param>
/// <param name="Row">The kit or look row name the value selects.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldRowSelectorCase(long Value, [property: DocumentText("a kit or look row name")] string Row) : IWorldRegisterCase;
/// <summary>A case a body register's value picks: one entry of a row selector or a look's attachment choice.</summary>
public interface IWorldRegisterCase {
    /// <summary>Gets the register value the case answers, a whole number.</summary>
    long Value { get; }
}
/// <summary>
/// The one reading of which case a body register's value picks, shared by every per-body choice a register makes (a row
/// selector, <see cref="WorldRowSelector.Match"/>, and a look's attachment choice, <see cref="WorldLookAttachment"/>), so
/// the server's selection, the client's composition and the tools agree on it.
/// </summary>
public static class WorldRegisterCases {
    private const long Fraction = ((1L << Puck.Maths.FixedQ4816.FractionBitCount) - 1L);

    /// <summary>Returns the first case whose value a register holds: a counter holding a whole number matches the case
    /// naming that number, and one holding a fraction matches none. Allocates nothing; a list of any case type passes
    /// here through the list's covariance, so the scan is one non-generic method with no runtime type lookup.</summary>
    /// <param name="cases">The cases, in the order they are read.</param>
    /// <param name="raw">The register's value as raw Q48.16 bits.</param>
    /// <returns>The matching case's index, or -1 when none matches.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="cases"/> is <see langword="null"/>.</exception>
    public static int Find(IReadOnlyList<IWorldRegisterCase> cases, long raw) {
        ArgumentNullException.ThrowIfNull(argument: cases);

        if ((raw & Fraction) != 0L) { return -1; }

        var value = (raw >> Puck.Maths.FixedQ4816.FractionBitCount);

        for (var index = 0; (index < cases.Count); index++) {
            if (cases[index].Value == value) { return index; }
        }

        return -1;
    }
}
