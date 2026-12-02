using System.Numerics;

namespace Puck.SignedDistance;

public sealed partial class SdfProgramBuilder {
    /// <summary>Inflates the entire field accumulated so far by a radius (rounds and fattens everything before it) —
    /// a field op: order it after everything it should inflate.</summary>
    /// <param name="radius">The inflation radius. A negative radius is legal and erodes instead — the decoder is a
    /// plain <c>d -= radius</c>, exact and 1-Lipschitz in both directions.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="radius"/> is not finite.</exception>
    public SdfProgramBuilder Dilate(float radius) {
        // Sign DELIBERATELY unconstrained (unlike Onion's thickness): `result.distance -= data0.x` is a pure offset of
        // a signed distance field, so a negative radius is an erosion — real geometry, not an empty field — and
        // SdfProgram's cull margin already folds MathF.Abs of this lane.
        return FiniteScalarTransform(
            op: SdfOp.Dilate,
            value: radius,
            paramName: nameof(radius),
            subject: "A dilation radius"
        );
    }
    /// <summary>Adds a bounded sinusoidal displacement to the field accumulated so far — surface relief (bumps,
    /// corrugation, a rippled skin) evaluated at the current point: the SDF-native answer to height/parallax mapping,
    /// where the relief is real geometry (it shadows and self-occludes). A field op (like <see cref="Onion"/>/
    /// <see cref="Dilate"/>): order it after the shapes it should displace. The separable <c>sin·sin·sin</c> basis is
    /// deterministic across both backends. Not 1-Lipschitz — the relief's gradient reaches <c>amplitude·‖frequency‖</c>,
    /// so the field can overestimate true distance by up to <c>1 + amplitude·‖frequency‖</c> and <c>AnalyzeLipschitz</c>
    /// bakes that as a conservative step clamp; keep <c>amplitude·‖frequency‖</c> moderate (a large product clamps the
    /// march to tiny steps). KEEP IN SYNC with SDF_OP_DISPLACE in Assets/Shaders/Sdf/field/sdf-map.hlsli.</summary>
    /// <param name="frequency">Per-axis angular frequency of the sinusoid (radians per world unit).</param>
    /// <param name="amplitude">Peak displacement added to the field (world units; 0 = an exact identity).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frequency"/> or <paramref name="amplitude"/> is
    /// not finite.</exception>
    public SdfProgramBuilder Displace(Vector3 frequency, float amplitude) {
        // Both are signed by construction (a negative frequency or amplitude reverses the relief's phase, which is a
        // real authoring choice), and every consumer of the amplitude takes its magnitude — SdfProgram's cull margin
        // and DisplaceWarpLipschitz both read MathF.Abs — so only finiteness is refused.
        RequireFinite(
            value: frequency,
            paramName: nameof(frequency),
            subject: "A displacement frequency"
        );
        RequireFinite(
            value: amplitude,
            paramName: nameof(amplitude),
            subject: "A displacement amplitude"
        );

        return Transform(
            data0: new Vector4(
                value: frequency,
                w: amplitude
            ),
            op: SdfOp.Displace
        );
    }
    /// <summary>Adds bounded hash-lattice fBm value noise to the field accumulated so far — irregular relief (terrain
    /// crags, bark, rock) where <see cref="Displace"/>'s periodic sine product reads as corrugation. A field op (like
    /// <see cref="Onion"/>/<see cref="Dilate"/>/<see cref="Displace"/>): order it after the shapes it should displace.
    /// The per-corner hash is integer-only PCG3D (bit-identical across both backends); the blend is deterministic
    /// float mul/add (±1 LSB). Not 1-Lipschitz — <c>AnalyzeLipschitz</c> bakes
    /// <c>1 + |amplitude|·frequency·(15/4)·√3·Σ(gain·lacunarity)ᵏ/Σgainᵏ</c> as a conservative step clamp; keep the
    /// <c>amplitude·frequency·lacunarity^octaves</c> budget moderate or the march crawls. The octave sum is host-
    /// normalized to <c>[-1, 1]</c>, so the outward surface reach is at most <c>|amplitude|</c>. KEEP IN SYNC with
    /// SDF_OP_NOISE_DISPLACE in Assets/Shaders/Sdf/field/sdf-map.hlsli.</summary>
    /// <param name="frequency">Base lattice frequency (cells per world unit; the sign is absorbed downstream).</param>
    /// <param name="amplitude">Peak displacement added to the field (world units; 0 = an exact identity).</param>
    /// <param name="octaves">Octave count, 1..<see cref="MaxNoiseOctaves"/>.</param>
    /// <param name="gain">Per-octave amplitude factor (finite, &gt; 0).</param>
    /// <param name="lacunarity">Per-octave frequency factor (finite, &gt; 0).</param>
    /// <param name="seed">Hash seed folded into every lattice corner.</param>
    /// <param name="masks">The relief's masks, emitted as data rows directly before it, whose weights multiply its
    /// displacement (<see cref="SdfReliefMask"/>); <see langword="null"/> or empty for an unmasked relief, whose
    /// instruction is then the same to the bit.</param>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is not finite or positive where required.</exception>
    /// <exception cref="ArgumentException"><paramref name="octaves"/> is outside 1..<see cref="MaxNoiseOctaves"/>, or
    /// <paramref name="masks"/> holds more than <see cref="SdfReliefMask.MaxMasks"/> masks or
    /// <see cref="SdfReliefMask.MaxRegions"/> regions.</exception>
    public SdfProgramBuilder NoiseDisplace(float frequency, float amplitude, int octaves = 4, float gain = 0.5f, float lacunarity = 2.0f, uint seed = 0u, IReadOnlyList<SdfReliefMask>? masks = null) =>
        NoiseDisplace(new Vector3(value: frequency), amplitude, octaves, gain, lacunarity, seed, masks);
    /// <summary>Adds fBm in the current point frame, with independent frequencies along its three axes.</summary>
    /// <param name="frequency">The base lattice frequencies, in cells per unit along each local axis.</param>
    /// <param name="amplitude">Maximum displacement in field units.</param>
    /// <param name="octaves">Number of noise octaves.</param>
    /// <param name="gain">Per-octave amplitude multiplier.</param>
    /// <param name="lacunarity">Per-octave frequency multiplier.</param>
    /// <param name="seed">Hash seed.</param>
    /// <param name="masks">Optional regions weighting the relief.</param>
    /// <returns>The program builder.</returns>
    public SdfProgramBuilder NoiseDisplace(Vector3 frequency, float amplitude, int octaves = 4, float gain = 0.5f, float lacunarity = 2.0f, uint seed = 0u, IReadOnlyList<SdfReliefMask>? masks = null) {
        RequireFinite(
            value: frequency,
            paramName: nameof(frequency),
            subject: "A noise frequency"
        );
        RequireFinite(
            value: amplitude,
            paramName: nameof(amplitude),
            subject: "A noise amplitude"
        );
        RequirePositive(
            value: gain,
            paramName: nameof(gain),
            subject: "A noise gain"
        );
        RequirePositive(
            value: lacunarity,
            paramName: nameof(lacunarity),
            subject: "A noise lacunarity"
        );

        if (
            (octaves < 1) ||
            (octaves > MaxNoiseOctaves)
        ) {
            throw new ArgumentException(
                message: $"NoiseDisplace octaves must be in 1..{MaxNoiseOctaves}; got {octaves}.",
                paramName: nameof(octaves)
            );
        }

        // The relief derives its normalization (1/Σ gainᵏ, so the summed noise stays in [-1, 1] before amplitude), the
        // invariant every bound channel (Lipschitz clamp, scoped reach, cull margin) reads |amplitude| against.
        var relief = new SdfNoiseDisplacement(
            Amplitude: amplitude,
            Frequency: frequency,
            Gain: gain,
            Lacunarity: lacunarity,
            Octaves: octaves,
            Seed: seed
        );

        relief.Validate();

        var rows = SdfReliefMask.RowCount(masks: (masks ?? []));

        SdfReliefMask.AppendRows(masks: (masks ?? []), rows: m_instructions);
        m_instructions.Add(item: relief.ToInstruction(rows: rows));

        return this;
    }
    /// <summary>Shells the entire field accumulated so far into a hollow skin of the given thickness — a field op:
    /// order it after everything it should shell.</summary>
    /// <param name="thickness">The shell half-thickness.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="thickness"/> is not finite and non-negative.</exception>
    public SdfProgramBuilder Onion(float thickness) {
        // The decoder is `d = abs(d) - thickness`: a negative thickness leaves the field strictly positive everywhere,
        // so the shell has no zero set at all — the op silently erases the geometry it was ordered after. (Unlike
        // Dilate, whose negative branch is a real erosion; see its remarks.)
        RequireNonNegative(
            value: thickness,
            paramName: nameof(thickness),
            subject: "An onion shell thickness"
        );

        return ScalarTransform(
            op: SdfOp.Onion,
            value: thickness
        );
    }
    /// <summary>Closes the scope opened by the matching <see cref="PushField"/> and composes its field back into the
    /// parent as one candidate, using the compose blend + smooth radius that <see cref="PushField"/> recorded. KEEP IN
    /// SYNC with SDF_OP_POP_FIELD in Assets/Shaders/Sdf/field/sdf-map.hlsli.</summary>
    /// <exception cref="InvalidOperationException">No field scope is open, or the scope emitted no shape.</exception>
    public SdfProgramBuilder PopField() {
        if (m_fieldScopes is not { Count: > 0 }) {
            throw new InvalidOperationException(message: "PopField was called with no open field scope (unbalanced PushField/PopField).");
        }

        var scope = m_fieldScopes.Pop();

        if (m_shapeCount == scope.ShapeCountAtOpen) {
            throw new InvalidOperationException(message: "A field scope (PushField/PopField) must contain at least one shape — an empty scope composes SDF_FAR_DISTANCE and would carve nothing.");
        }

        // The POP carries the compose blend (Blend lane, header.z) and its smooth radius (Data1.x) — the SAME lanes a
        // ShapeBlend uses, because the shader treats a POP as just another candidate through the shared blend tail.
        m_instructions.Add(item: new SdfInstruction(
            Blend: ((uint)scope.Blend),
            Data0: scope.Data0,
            Data1: new Vector4(
                w: 0f,
                x: MathF.Max(
                    x: 0f,
                    y: scope.Smooth
                ),
                y: 0f,
                z: scope.StepCount
            ),
            Material: 0,
            Op: SdfOp.PopField,
            Shape: 0
        ));

        return this;
    }
    /// <summary>Closes the scope and composes its field via linear morphing interpolation driven by an instance render lane.</summary>
    /// <param name="laneIndex">The render lane index in [0, 3].</param>
    /// <param name="from">The lane threshold for t = 0.</param>
    /// <param name="to">The lane threshold for t = 1.</param>
    public SdfProgramBuilder PopFieldMorph(int laneIndex, float from, float to) {
        if (m_fieldScopes is not { Count: > 0 }) {
            throw new InvalidOperationException(message: "PopField was called with no open field scope (unbalanced PushField/PopField).");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(
            value: laneIndex,
            paramName: nameof(laneIndex)
        );
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: laneIndex,
            other: 3,
            paramName: nameof(laneIndex)
        );
        RequireFinite(
            value: from,
            paramName: nameof(from),
            subject: "A morph from value"
        );
        RequireFinite(
            value: to,
            paramName: nameof(to),
            subject: "A morph to value"
        );

        if (from == to) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(to),
                message: "A morph from/to pair must differ, or t = (lane - from) / (to - from) divides by zero."
            );
        }

        var scope = m_fieldScopes.Pop();

        m_fieldScopes.Push(item: (
            SdfBlendOp.Morph,
            0f,
            scope.ShapeCountAtOpen,
            new Vector4(
            w: 0f,
            x: ((float)((uint)laneIndex)),
            y: from,
            z: to
        ),
            0f
        ));

        return PopField();
    }

    private SdfProgramBuilder PopFieldStairs(SdfBlendOp blendOp, float radius, int steps) {
        if (m_fieldScopes is not { Count: > 0 }) {
            throw new InvalidOperationException(message: "PopField was called with no open field scope (unbalanced PushField/PopField).");
        }

        RequireFinite(
            value: radius,
            paramName: nameof(radius),
            subject: "A stairs blend radius"
        );
        // A zero radius is exactly a plain Union/Subtraction pop; that composition has one spelling.
        RequirePositive(
            value: radius,
            paramName: nameof(radius),
            subject: "A stairs blend radius"
        );

        if (steps < 1) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(steps),
                message: "A stairs blend step count must be at least 1."
            );
        }

        var scope = m_fieldScopes.Pop();

        m_fieldScopes.Push(item: (
            blendOp,
            radius,
            scope.ShapeCountAtOpen,
            default,
            ((float)steps)
        ));

        return PopField();
    }

    /// <summary>Closes the scope and composes its field via continuous stairs union.</summary>
    /// <param name="radius">The blend radius (&gt; 0).</param>
    /// <param name="steps">The integer step count (>= 1).</param>
    public SdfProgramBuilder PopFieldStairsUnion(float radius, int steps) =>
        PopFieldStairs(
            blendOp: SdfBlendOp.StairsUnion,
            radius: radius,
            steps: steps
        );
    /// <summary>Closes the scope and composes its field via continuous stairs subtraction.</summary>
    /// <param name="radius">The blend radius (&gt; 0).</param>
    /// <param name="steps">The integer step count (>= 1).</param>
    public SdfProgramBuilder PopFieldStairsSubtraction(float radius, int steps) =>
        PopFieldStairs(
            blendOp: SdfBlendOp.StairsSubtraction,
            radius: radius,
            steps: steps
        );
    /// <summary>Opens a scoped field accumulator (<see cref="SdfOp.PushField"/>): every accumulator-reading op emitted
    /// until the matching <see cref="PopField"/> — the intersection family, and the <see cref="Onion"/>/
    /// <see cref="Dilate"/>/<see cref="Displace"/> field ops — acts on this scope's shapes alone, not on everything
    /// emitted before it. Pair it with <see cref="PopField"/> to compose the scope back into the parent field; the
    /// <paramref name="compose"/> blend + <paramref name="smooth"/> given here are baked onto the pop instruction (a
    /// Union compose keeps the scope far-neutral, so a scoped instance stays cullable and segment-eligible; an
    /// intersection-family compose composes the scope globally, unmaskable). The scope must contain at least one shape,
    /// nest no deeper than <see cref="MaxFieldScopeDepth"/>, and close (via <see cref="PopField"/>) before
    /// <see cref="Build"/> or an enclosing <see cref="EndInstance"/>. A scope touches only the field, not the point, so
    /// per-shape cull bounds inside it stay sound and <see cref="ResetPoint"/> works as usual. KEEP IN SYNC with
    /// SDF_OP_PUSH_FIELD in Assets/Shaders/Sdf/field/sdf-map.hlsli.</summary>
    /// <param name="compose">How the closed scope's field composes back into the parent (default <see cref="SdfBlendOp.Union"/>).</param>
    /// <param name="smooth">The smooth/chamfer radius of the <paramref name="compose"/> blend (ignored by the hard blends).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="smooth"/> is not finite, or
    /// <paramref name="compose"/> is not a defined <see cref="SdfBlendOp"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="compose"/> requires dedicated scope parameters.</exception>
    /// <exception cref="InvalidOperationException">The scope would nest deeper than <see cref="MaxFieldScopeDepth"/>.</exception>
    public SdfProgramBuilder PushField(SdfBlendOp compose = SdfBlendOp.Union, float smooth = 0f) {
        // PopField bakes MathF.Max(0f, smooth) onto the POP instruction, which absorbs a negative radius but not NaN.
        RequireFinite(
            value: smooth,
            paramName: nameof(smooth),
            subject: "A field-scope compose smooth radius"
        );
        // compose doesn't flow through Shape() (PopField writes it directly onto its own instruction), so it needs its
        // own enum-floor check rather than inheriting Shape()'s.
        RequireDefined(
            value: compose,
            paramName: nameof(compose)
        );

        if (compose is SdfBlendOp.Morph or SdfBlendOp.StairsUnion or SdfBlendOp.StairsSubtraction) {
            throw new ArgumentException(
                message: $"Blend operation '{compose}' requires dedicated parameters; use PushFieldMorph or PushFieldStairs instead.",
                paramName: nameof(compose)
            );
        }

        var openDepth = (m_fieldScopes?.Count ?? 0);

        if (openDepth >= MaxFieldScopeDepth) {
            throw new InvalidOperationException(message: $"PushField would nest a field scope deeper than the depth-{MaxFieldScopeDepth} cap. Close the open scope (PopField) before opening another.");
        }

        (m_fieldScopes ??= new(capacity: MaxFieldScopeDepth)).Push(item: (compose, smooth, m_shapeCount, default, 0f));

        // A bare marker: the compose blend + smooth ride the POP instruction (a POP is the candidate), so the PUSH
        // carries no data — the shader only saves the accumulator and reseeds. Not routed through Transform() because
        // that path is byte-for-byte the pre-scope emission and must not gain a new caller here.
        m_instructions.Add(item: new SdfInstruction(
            Blend: 0,
            Data0: default,
            Data1: default,
            Material: 0,
            Op: SdfOp.PushField,
            Shape: 0
        ));

        return this;
    }
    /// <summary>Opens a field scope that will compose back into the parent via continuous linear morphing interpolation.</summary>
    /// <param name="laneIndex">The render lane index in [0, 3].</param>
    /// <param name="from">The lane threshold for t = 0.</param>
    /// <param name="to">The lane threshold for t = 1.</param>
    public SdfProgramBuilder PushFieldMorph(int laneIndex, float from, float to) {
        ArgumentOutOfRangeException.ThrowIfNegative(
            value: laneIndex,
            paramName: nameof(laneIndex)
        );
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            value: laneIndex,
            other: 3,
            paramName: nameof(laneIndex)
        );
        RequireFinite(
            value: from,
            paramName: nameof(from),
            subject: "A morph from value"
        );
        RequireFinite(
            value: to,
            paramName: nameof(to),
            subject: "A morph to value"
        );

        if (from == to) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(to),
                message: "A morph from/to pair must differ, or t = (lane - from) / (to - from) divides by zero."
            );
        }

        var openDepth = (m_fieldScopes?.Count ?? 0);

        if (openDepth >= MaxFieldScopeDepth) {
            throw new InvalidOperationException(message: $"PushField would nest a field scope deeper than the depth-{MaxFieldScopeDepth} cap. Close the open scope (PopField) before opening another.");
        }

        (m_fieldScopes ??= new(capacity: MaxFieldScopeDepth)).Push(item: (
            SdfBlendOp.Morph,
            0f,
            m_shapeCount,
            new Vector4(
            w: 0f,
            x: ((float)((uint)laneIndex)),
            y: from,
            z: to
        ),
            0f
        ));

        m_instructions.Add(item: new SdfInstruction(
            Blend: 0,
            Data0: default,
            Data1: default,
            Material: 0,
            Op: SdfOp.PushField,
            Shape: 0
        ));

        return this;
    }
    /// <summary>Opens a field scope that will compose back into the parent via continuous stairs.</summary>
    /// <param name="radius">The blend radius (&gt; 0).</param>
    /// <param name="steps">The integer step count (>= 1).</param>
    /// <param name="subtraction">Whether the stairs compose is subtraction (true) or union (false).</param>
    public SdfProgramBuilder PushFieldStairs(float radius, int steps, bool subtraction = false) {
        RequireFinite(
            value: radius,
            paramName: nameof(radius),
            subject: "A stairs blend radius"
        );
        // A zero radius is exactly a plain Union/Subtraction pop; that composition has one spelling.
        RequirePositive(
            value: radius,
            paramName: nameof(radius),
            subject: "A stairs blend radius"
        );

        if (steps < 1) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(steps),
                message: "A stairs blend step count must be at least 1."
            );
        }

        var openDepth = (m_fieldScopes?.Count ?? 0);

        if (openDepth >= MaxFieldScopeDepth) {
            throw new InvalidOperationException(message: $"PushField would nest a field scope deeper than the depth-{MaxFieldScopeDepth} cap. Close the open scope (PopField) before opening another.");
        }

        (m_fieldScopes ??= new(capacity: MaxFieldScopeDepth)).Push(item: (
            (subtraction
            ? SdfBlendOp.StairsSubtraction
            : SdfBlendOp.StairsUnion),
            radius,
            m_shapeCount,
            default,
            ((float)steps)
        ));

        m_instructions.Add(item: new SdfInstruction(
            Blend: 0,
            Data0: default,
            Data1: default,
            Material: 0,
            Op: SdfOp.PushField,
            Shape: 0
        ));

        return this;
    }
    /// <summary>Opens a field scope that will compose back into the parent via continuous stairs union.</summary>
    /// <param name="radius">The blend radius (&gt; 0).</param>
    /// <param name="steps">The integer step count (>= 1).</param>
    public SdfProgramBuilder PushFieldStairsUnion(float radius, int steps) =>
        PushFieldStairs(
            radius: radius,
            steps: steps,
            subtraction: false
        );
    /// <summary>Opens a field scope that will compose back into the parent via continuous stairs subtraction.</summary>
    /// <param name="radius">The blend radius (&gt; 0).</param>
    /// <param name="steps">The integer step count (>= 1).</param>
    public SdfProgramBuilder PushFieldStairsSubtraction(float radius, int steps) =>
        PushFieldStairs(
            radius: radius,
            steps: steps,
            subtraction: true
        );
}
