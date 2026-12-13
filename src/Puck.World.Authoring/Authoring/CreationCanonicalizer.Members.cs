using System.Numerics;
using Puck.Assets.Documents;
using Puck.Maths;

namespace Puck.World.Authoring;

public static partial class CreationCanonicalizer {
    // Where a check reports, spelled only when it reports: a member's path as written (`schema`), or one member of a listed
    // element (`shapes[3].cells`), whose index is formatted into the text when a violation names it. Validation visits
    // every element of a large document and refuses few, so the per-element paths it hands its checks are never built
    // for an element that passes.
    private readonly record struct ErrorPath(string List, int Index = -1, string? Member = null) {
        public static implicit operator ErrorPath(string path) => new(List: path);
        public static implicit operator string(ErrorPath path) => path.ToString();
        public override string ToString() => ((Index < 0) ? (List + Member) : $"{List}[{Index}]{Member}");
    }
    // Whether a member a deserialized document must author was omitted, asked before the members are gathered to name it
    // (ReportsAbsentMembers), so an element that authors them all gathers nothing.
    private static bool Absent(object? value) => (value is null);
    // A document that omits a member every entry of its kind must author deserializes with the member null, and every
    // later check reads its value, so the omission is named here rather than left to throw inside the first read.
    private static bool ReportsAbsentMembers(List<DocumentValidationError> errors, (string Name, object? Value)[] members, string noun, string path, string subject) {
        var absent = false;

        foreach (var (name, value) in members) {
            if (value is null) {
                absent = true;
                errors.Add(item: new(
                    Message: $"{subject} omits {name}, which every {noun} must author.",
                    Path: $"{path}.{name}"
                ));
            }
        }

        return absent;
    }
    // A zero quaternion is finite but carries no rotation to normalize into: Quaternion.Normalize divides by its
    // zero magnitude and returns (NaN, NaN, NaN, NaN), so the emitter that trusts a validated rotation reads NaN
    // silently unless this is refused here, before normalization ever runs.
    private static bool IsZero(Quaternion quaternion) =>
        ((quaternion.X == 0f) && (quaternion.Y == 0f) && (quaternion.Z == 0f) && (quaternion.W == 0f));
    // Shared by every authored rotation a shape, text run, or animation frame transform carries.
    private static void ValidateRotation(Quaternion rotation, ErrorPath path, List<DocumentValidationError> errors) {
        if (!VectorFunctions.IsFinite(rotation: rotation)) {
            errors.Add(item: new(
                Message: "rotation is non-finite.",
                Path: path
            ));
        } else if (IsZero(quaternion: rotation)) {
            errors.Add(item: new(
                Message: "rotation is a zero quaternion; a zero rotation isn't a rotation.",
                Path: path
            ));
        }
    }
}
