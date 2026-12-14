using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

public sealed partial class SdfFieldEvaluator {
    private InfluenceWalk? m_influenceWalk;
    private OwnedBuffer<FixedQ4816>? m_influenceLow;
    private OwnedBuffer<FixedQ4816>? m_influenceHigh;

    /// <summary>Reads the gradient of the second owner's share after the selected pair is renormalized, by central
    /// differences a fixed step either way along each axis: a function of the field and the point alone, independent of
    /// backend, tessellation and vertex normal.</summary>
    /// <param name="position">The exact rest point.</param>
    /// <param name="shapeOwners">One zero-based owner index per shape instruction, in stream order.</param>
    /// <param name="ownerCount">The owners.</param>
    /// <param name="first">The first owner of the pair.</param>
    /// <param name="second">The owner whose share is differentiated.</param>
    /// <param name="step">The stencil's half width, in field units; positive and narrower than the blend zone it
    /// differentiates.</param>
    /// <param name="gradient">Receives the gradient, in reciprocal field units.</param>
    /// <returns>False when a tap leaves the field or the pair holds no share there.</returns>
    public bool ReadInfluenceGradient(FixedPosition position, IReadOnlyList<int> shapeOwners, int ownerCount, int first, int second, FixedQ4816 step, out FixedVector3 gradient) {
        gradient = FixedVector3.Zero;
        m_influenceLow ??= m_storage.Buffer<FixedQ4816>(0);
        m_influenceHigh ??= m_storage.Buffer<FixedQ4816>(0);
        m_influenceLow.Resize(ownerCount, clear: false, preserve: false);
        m_influenceHigh.Resize(ownerCount, clear: false, preserve: false);
        Span<FixedQ4816> derivatives = stackalloc FixedQ4816[3];

        for (var axis = 0; (axis < 3); axis++) {
            var offset = new FixedVector3(X: ((axis == 0) ? step : FixedQ4816.Zero), Y: ((axis == 1) ? step : FixedQ4816.Zero), Z: ((axis == 2) ? step : FixedQ4816.Zero));

            if (!ReadInfluences(position: (position + (-offset)), shapeOwners: shapeOwners, shares: m_influenceLow) || !ReadInfluences(position: (position + offset), shapeOwners: shapeOwners, shares: m_influenceHigh)) { return false; }
            var lowTotal = (m_influenceLow[first] + m_influenceLow[second]);
            var highTotal = (m_influenceHigh[first] + m_influenceHigh[second]);

            if ((lowTotal <= FixedQ4816.Zero) || (highTotal <= FixedQ4816.Zero)) { return false; }
            derivatives[axis] = (((m_influenceHigh[second] / highTotal) - (m_influenceLow[second] / lowTotal)) / (step + step));
        }
        gradient = new(X: derivatives[0], Y: derivatives[1], Z: derivatives[2]);
        return true;
    }
    /// <summary>Reads owner shares through the same field composition and scopes as the render point reading.
    /// Culling is disabled: a contributor with a small share must not disappear from the influence vector.</summary>
    /// <param name="position">The exact rest point.</param>
    /// <param name="shapeOwners">One zero-based owner index per shape instruction, in stream order.</param>
    /// <param name="shares">Receives one share per owner. The caller retains this buffer across readings.</param>
    /// <returns>False when the field or a cross-owner blend cannot be represented.</returns>
    public bool ReadInfluences(FixedPosition position, IReadOnlyList<int> shapeOwners, Span<FixedQ4816> shares) {
        if (!TryWorldPoint(position: position, worldPosition: out var point)) { return false; }
        var influence = m_influenceWalk;

        if (influence is null) { m_influenceWalk = influence = new(m_storage); }
        influence.Reset(shapeOwners, shares.Length);
        var primer = PointPrimer.None;
        var power = new PowerWork();
        var walked = 0L;

        _ = WalkPoints(0, m_instructions.Length, point, [], ref primer, ref walked, ref power, influence);
        influence.Result.CopyTo(destination: shares);
        return influence.Valid;
    }

    // The vector is kept beside the existing interpreter, never a second field walk. One reader belongs to one
    // evaluator, just like its power memo. Scope slots own their arrays so a nested candidate cannot overwrite a parent.
    private sealed class InfluenceWalk(NativeStorage storage) {
        private readonly OwnedBuffer<FixedQ4816> m_vectors = storage.Buffer<FixedQ4816>(0);
        private int m_count;
        private Span<FixedQ4816> Row(int depth) => m_vectors.AsSpan(depth * m_count, m_count);
        private IReadOnlyList<int> m_owners = [];

        private int m_leaf;
        private int m_depth;

        public ReadOnlySpan<FixedQ4816> Result => Row(0);
        public bool Valid { get; private set; }

        public void Reset(IReadOnlyList<int> owners, int length) {
            m_owners = owners; m_leaf = 0; m_depth = 0; Valid = true;
            m_count = length;
            m_vectors.Resize(checked(length * (SdfProgramBuilder.MaxFieldScopeDepth + 1)), clear: false, preserve: false);
            Row(0).Clear();
        }
        public int NextLeaf() => ((m_leaf < m_owners.Count) ? m_owners[m_leaf++] : -1);
        public void Push() => Row(++m_depth).Clear();
        public void Leaf(in CompiledInstruction instruction, FixedQ4816 current, FixedQ4816 candidate, int owner) {
            if ((owner < 0) || (owner >= m_count)) { Valid = false; return; }
            var vector = Row(m_depth);
            var alone = true;

            for (var at = 0; (alone && (at < m_count)); at++) { alone = ((at == owner) || (vector[at] == FixedQ4816.Zero)); }
            var share = Share(instruction.Blend, instruction.Data1X, current, candidate, FixedQ4816.Zero, alone);

            for (var at = 0; (at < m_count); at++) {
                vector[at] = FixedQ4816.Lerp(vector[at], ((at == owner) ? FixedQ4816.One : FixedQ4816.Zero), share);
            }
        }
        public void Pop(in CompiledInstruction instruction, FixedQ4816 current, FixedQ4816 candidate) {
            if (instruction.ScopeScale > 0L) { candidate = ScaleScope(candidate: candidate, scale: instruction.ScopeScale); }
            var child = Row(m_depth--);
            var parent = Row(m_depth);
            var share = Share(instruction.Blend, instruction.Data1X, current, candidate, PopOperand(instruction: in instruction), (parent.SequenceEqual(other: child) || !parent.ContainsAnyExcept(value: FixedQ4816.Zero)));

            for (var at = 0; (at < m_count); at++) { parent[at] = FixedQ4816.Lerp(parent[at], child[at], share); }
        }

        private FixedQ4816 Share(uint blend, FixedQ4816 smooth, FixedQ4816 current, FixedQ4816 candidate, FixedQ4816 operand, bool sameOwner) {
            var value = (SdfBlendOp)blend;
            var smoothed = (SdfFieldBlends.SmoothKindOf(value: value) != SdfSmoothKind.None);

            // Every smooth kind blends over one band, so an owner's share ramps across it alike whichever kind rounds the
            // seam: the candidate's share is ½ + ½(x − y)/k in the role's polarity frame.
            if ((smooth > FixedQ4816.Zero) && smoothed) {
                var difference = (SdfFieldBlends.RoleOf(value: value) switch {
                    SdfBlendRole.Union => (current - candidate),
                    SdfBlendRole.Intersection => (candidate - current),
                    _ => (-candidate - current),
                });

                return FixedQ4816.Clamp(value: (Half + ((Half * difference) / smooth)), minimum: FixedQ4816.Zero, maximum: FixedQ4816.One);
            }
            if (!sameOwner && !smoothed && !SdfFieldBlends.IsHardSeamOf(value: value)) { Valid = false; }
            return (CandidateWins(blend: blend, candidate: candidate, current: current, smoothRadius: smooth, operand: operand) ? FixedQ4816.One : FixedQ4816.Zero);
        }
    }
}
