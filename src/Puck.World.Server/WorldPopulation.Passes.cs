using Puck.Maths;

namespace Puck.World.Server;

// THE ROWS A BODY PASSES. A solid row some body may pass lives by row in the contact providers' live set: one that
// names pass registers (WorldSolid.Passes), which a body holding one of them nonzero meets none of the colliders of,
// and one met from one side (WorldSolid.From), which a body meets only while it stands clear of it on that side. The
// invariant: every query a body's own step makes (its ride, its motion program's sweeps, its supports and step-ups,
// the growth its size asks for, the escape a kit change makes) runs with that body's masks on the set and no other's,
// and no query runs with a mask while another thread reads the set. What enforces it: HoldPasses is the one door that
// sets the masks; it refuses inside a kit partition, and a body that passes a row is never planned into one
// (PassesRows beside StepIsLocal), so a mask is only ever set on the serial path, around that body's own work. A side
// is decided once, from the pose the body holds as the scope opens, so a body keeps one answer for the whole of a step.
// Where it stops: the rigid solve, body pairs and navigation read neither, so a rigid body meets every such row and a
// route plans as if each stands.
public sealed partial class WorldPopulation {
    // The most words of a side mask read on the stack: the sided rows of an ordinary world. A world with more rents.
    private const int StackSideMaskWords = 16;

    /// <summary>Opens a body's passes on the live contact set (<see cref="WorldColliderSet.HoldPasses"/>): until the
    /// scope ends, every query leaves out each gated row one of whose pass registers the body holds nonzero, and each
    /// sided row the body does not stand clear of. Opens nothing in a world whose solids name no pass and no
    /// side.</summary>
    /// <param name="index">The body's entity index.</param>
    /// <returns>The scope, which gives back the previous masks when disposed.</returns>
    /// <exception cref="InvalidOperationException">A kit partition is running.</exception>
    internal WorldColliderSet.PassSweep HoldPasses(int index) {
        if ((MovingSolids is not { } set) || (set.PassSlots.IsEmpty && (set.SideMaskWords == 0))) {
            return default;
        }

        var held = HeldPasses(index: index, slots: set.PassSlots);
        var words = set.SideMaskWords;
        var sides = ((words <= StackSideMaskWords) ? stackalloc ulong[words] : new ulong[words].AsSpan());

        if (PassedSides(index: index, passed: sides, set: set) || (held != 0UL)) {
            ThrowIfPartitioned();
        }
        // A body passing none still opens its scope when another body's masks stand (a scope opened inside another).
        return set.HoldPasses(held: held, sides: sides);
    }
    // Whether a body passes any row some body may pass, so its step runs serially, where its masks may be set.
    private bool PassesRows(int index) {
        if (MovingSolids is not { } set) { return false; }
        if (HeldPasses(index: index, slots: set.PassSlots) != 0UL) { return true; }

        var words = set.SideMaskWords;

        if (words == 0) { return false; }

        var sides = ((words <= StackSideMaskWords) ? stackalloc ulong[words] : new ulong[words].AsSpan());

        return PassedSides(index: index, passed: sides, set: set);
    }
    // A body's held mask: bit i set when it holds the counter in the set's i-th pass slot nonzero.
    private ulong HeldPasses(int index, ReadOnlySpan<int> slots) {
        var held = 0UL;

        for (var bit = 0; (bit < slots.Length); bit++) {
            if (m_actionStateLane.Counter(ordinal: index, slot: slots[bit]) != FixedQ4816.Zero) {
                held |= (1UL << bit);
            }
        }
        return held;
    }
    // The sided rows a body passes where it stands (WorldColliderSet.PassedSides), none for a slot without a body.
    private bool PassedSides(int index, WorldColliderSet set, Span<ulong> passed) {
        if (m_entries[index].Body is not { } body) {
            passed.Clear();

            return false;
        }

        return set.PassedSides(orientation: body.FixedOrientation, passed: passed, position: body.FixedPosition,
            travel: (body.FixedPosition - body.FixedPreviousPosition).Length, volumes: body.ScaledColliderVolumes());
    }
}
