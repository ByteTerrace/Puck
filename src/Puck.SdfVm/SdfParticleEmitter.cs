using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// What a particle throws where it lands (<see cref="SdfParticleEmitter.Burst"/>): particles that leave the place at one
/// speed, each in a hashed direction about the world's up, and fall back under one acceleration.
/// </summary>
/// <param name="Count">The particles one landing throws, at most <see cref="SdfFrameSampled.MaxBurst"/>; zero throws
/// none.</param>
/// <param name="Life">The seconds each thrown particle flies before it is gone.</param>
/// <param name="Speed">The speed each leaves at, metres a second.</param>
/// <param name="Lift">The share of that speed that is upward, in <c>[0, 1]</c>; the rest is outward.</param>
/// <param name="Gravity">The acceleration that pulls each down, metres a second squared.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdfParticleBurst(int Count, float Life, float Speed, float Lift, float Gravity) {
    /// <summary>Gets whether a landing throws anything: at least one particle, for a time above zero.</summary>
    public bool IsLive => ((Count > 0) && (Life > 0f) && float.IsFinite(f: Life));
}
/// <summary>
/// How an emitter's particles land (<see cref="SdfParticleEmitter.Landing"/>): the shelter the world's shadow solution
/// draws for them, a depth layer along the field's velocity (<see cref="SdfMeshShadowCascades.CoverEntry"/>).
/// </summary>
/// <param name="Texels">The texels along each side of the shelter's layer; zero lands nothing.</param>
/// <param name="Reach">The reach, in metres from the eye in every direction, the shelter covers: as far as a particle of
/// the field's cell about a view stands from the eye.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdfParticleLanding(int Texels, float Reach) {
    /// <summary>Gets whether the field lands: a layer of some texels over a reach above zero.</summary>
    public bool IsLive => ((Texels > 0) && (Reach > 0f) && float.IsFinite(f: Reach));
}
/// <summary>
/// A particle emitter: a field of particles that fills a cell about each view and drifts through it at one velocity,
/// each particle drawn as a streak the length it travels in <see cref="Exposure"/>. Presentation only: a producer hands
/// the frame its emitters (<see cref="SdfFrameContent.Particles"/>), and the renderer reads them from the frame's
/// sampled table (<see cref="SdfFrameSampled"/>, <c>frame/sdf-particle-emitter.hlsli</c>).
/// <para>
/// A particle is generated, never stored. The field repeats every cell (twice <see cref="HalfExtent"/> along each axis)
/// and stands in the world, so a view draws the copy of each particle nearest its camera and two views see one particle
/// in one place. A particle's place in the cell is a hash of <see cref="Seed"/> and its index, moved by the emitter's
/// drift (<see cref="DriftOf"/>) at the particle's own speed, one of <see cref="SdfFrameSampled.EmitterSpeedSteps"/>
/// steps either side of the emitter's by <see cref="SpeedSpread"/>; the steps make its place an exact closed form of
/// the drift however long the world has run. Each time a particle crosses the cell along the axis the emitter crosses
/// it fastest (<see cref="FastestAxis"/>) it takes a new place on the other two, so no two crossings follow one path.
/// </para>
/// <para>
/// A particle that lands (<see cref="Lands"/>) and stands behind the surface its view shows walks its path back across
/// the view's depth to where it crossed in front of that surface, which is where it landed and how long ago: it draws no
/// streak below there, and for the burst's life (<see cref="Burst"/>) the same particle draws as that many particles
/// leaving the place along the surface's normal, each on an arc that is a closed form of its age. A field that follows
/// the views takes the world's shelter besides (<see cref="SdfMeshShadowCascades.CoverOf"/>): a particle in its shadow is
/// not drawn. An anchored field comes from under its own edge, takes no shelter, and lands on whatever its view shows
/// below it.
/// </para>
/// </summary>
[StructLayout(LayoutKind.Auto)]
public readonly record struct SdfParticleEmitter {
    /// <summary>The most emitters one frame carries; a producer's emitters past it are dropped.</summary>
    public const int MaxEmitters = SdfFrameSampled.MaxEmitters;
    /// <summary>The most particles one frame's emitters generate together in a view; an emitter whose particles pass it
    /// generates only those that fit.</summary>
    public const int MaxParticles = SdfFrameSampled.MaxParticles;
    /// <summary>The largest magnitude of <see cref="Phase"/> the renderer draws; a larger one draws as this.</summary>
    public const float MaxPhase = 0.95f;

    /// <summary>Gets how many particles the emitter's cell holds; zero draws none.</summary>
    public int Count { get; init; }
    /// <summary>Gets the seed every particle's hash is keyed on.</summary>
    public uint Seed { get; init; }
    /// <summary>Gets the half extents of the emitter's cell about each view, metres; positive on every axis.</summary>
    public Vector3 HalfExtent { get; init; }
    /// <summary>Gets the velocity the field drifts at, metres a second in world space.</summary>
    public Vector3 Velocity { get; init; }
    /// <summary>Gets the share of the emitter's speed a particle's own speed may differ from it by, in
    /// <c>[0, 0.5]</c>.</summary>
    public float SpeedSpread { get; init; }
    /// <summary>Gets the seconds of travel a particle's streak covers; zero draws a point.</summary>
    public float Exposure { get; init; }
    /// <summary>Gets a particle's width, metres.</summary>
    public float Width { get; init; }
    /// <summary>Gets the share of the light reaching a particle that it returns toward the eye, linear scene colour: the
    /// sky's light about it and each ranged light's that reaches it.</summary>
    public Vector3 Scatter { get; init; }
    /// <summary>Gets the anisotropy a particle returns each light's by, the Henyey-Greenstein parameter between
    /// <c>-<see cref="MaxPhase"/></c> and <see cref="MaxPhase"/>: zero returns it alike every way, a positive value
    /// mostly onward, so a particle between the eye and a light is the brightest. The sky's light about a particle
    /// arrives from every way and takes no phase.</summary>
    public float Phase { get; init; }
    /// <summary>Gets the light a particle emits, linear scene colour in nits.</summary>
    public Vector3 Emission { get; init; }
    /// <summary>Gets the share of the cell's half extent a particle's light fades to nothing over at the cell's faces,
    /// in <c>(0, 1]</c>, so no particle appears or leaves at full strength where the field repeats.</summary>
    public float Fade { get; init; }
    /// <summary>Gets how the field's particles land and the shelter drawn for them; <see langword="default"/> lands
    /// nothing.</summary>
    public SdfParticleLanding Landing { get; init; }
    /// <summary>Gets whether a particle lands (<see cref="Landing"/>).</summary>
    public bool Lands => Landing.IsLive;
    /// <summary>Gets what a particle throws where it lands; <see langword="default"/> throws nothing. Read only while
    /// <see cref="Lands"/>.</summary>
    public SdfParticleBurst Burst { get; init; }
    /// <summary>Gets the world position the emitter's cell stands at, metres: every view draws that one cell, and a
    /// particle that leaves it by one face returns by the opposite one. <see langword="null"/> fills a cell about each
    /// view. An anchored particle comes from its cell, not from the sky, so one that lands is hidden only below the
    /// surface under it.</summary>
    public Vector3? Anchor { get; init; }
    /// <summary>Gets whether a particle starts each crossing of <see cref="FastestAxis"/> at rest and gathers speed
    /// steadily, crossing in the time a steady one takes: its speed there runs from nothing to twice the emitter's, as
    /// a thing let fall does.</summary>
    public bool Accelerates { get; init; }
    /// <summary>Gets the turn of the emitter's cell about the world's up, radians, right-handed (a cell turned a quarter
    /// turn lays its X axis along the world's -Z): <see cref="HalfExtent"/> and <see cref="FastestAxis"/> are the turned
    /// cell's, and <see cref="Velocity"/> stays in world space. The particle pass turns each particle back
    /// (<c>sdfParticleTurn</c> in frame/sdf-particle-emitter.hlsli).</summary>
    public float Yaw { get; init; }
    /// <summary>Gets the shade program whose <see cref="SdfShadePhase.Particle"/> phase gives each particle's light, or
    /// <see langword="null"/> for the engine's: its <see cref="Emission"/> and its <see cref="Scatter"/> of the light
    /// arriving at it, each spread over its streak by the share of the exposure a texel holds it for.</summary>
    public SdfShadeProgram? Program { get; init; }
    /// <summary>Gets <see cref="Velocity"/> in the turned cell's axes, which the field's closed form drifts along.</summary>
    public Vector3 CellVelocity {
        get {
            var (sin, cos) = MathF.SinCos(x: Yaw);

            return new Vector3(x: ((cos * Velocity.X) - (sin * Velocity.Z)), y: Velocity.Y, z: ((sin * Velocity.X) + (cos * Velocity.Z)));
        }
    }

    /// <summary>Gets whether the emitter draws anything: it holds a particle, its cell has a volume, and its particles
    /// return or emit light.</summary>
    public bool IsLive => (
        (Count > 0) && (HalfExtent.X > 0f) && (HalfExtent.Y > 0f) && (HalfExtent.Z > 0f) &&
        ((Scatter != Vector3.Zero) || (Emission != Vector3.Zero))
    );
    /// <summary>Gets the axis (0, 1 or 2) the field crosses its cell fastest along: the one whose velocity is the
    /// largest share of its cell's extent.</summary>
    public int FastestAxis {
        get {
            var rate = (Vector3.Abs(value: CellVelocity) / Vector3.Max(value1: HalfExtent, value2: new Vector3(value: 1e-6f)));

            return (((rate.X >= rate.Y) && (rate.X >= rate.Z)) ? 0 : ((rate.Y >= rate.Z) ? 1 : 2));
        }
    }

    /// <summary>Returns how far the field has drifted across its cell along each axis at a presented tick: the share of
    /// a crossing in <c>[0, 1)</c>, and the whole crossings before it modulo
    /// <see cref="SdfFrameSampled.EmitterWrapPeriod"/>. The velocity is integrated from engine tick zero with the
    /// rounding of <see cref="PresentedTick.Integrate"/>, so the result is as exact after a day as after a second.</summary>
    /// <param name="clock">The presented tick the frame draws.</param>
    /// <returns>The share of a crossing along each axis, and the whole crossings along each.</returns>
    public (Vector3 Share, Vector3 Whole) DriftOf(PresentedTick clock) {
        Span<float> share = stackalloc float[3];
        Span<float> whole = stackalloc float[3];
        var drift = CellVelocity;

        for (var axis = 0; (axis < 3); axis++) {
            var cell = (2d * HalfExtent[axis]);
            var velocity = ((double)drift[axis]);

            if (!(cell > 0d) || (velocity == 0d) || !double.IsFinite(d: velocity)) { continue; }

            var crossings = (clock.Integrate(modulus: (SdfFrameSampled.EmitterWrapPeriod * cell), ratePerSecond: velocity) / cell);
            var floor = Math.Floor(d: crossings);

            share[axis] = (float)Math.Min(val1: (crossings - floor), val2: 0.99999994d);
            whole[axis] = (float)(((long)floor) & (SdfFrameSampled.EmitterWrapPeriod - 1));
        }

        return (new Vector3(values: share), new Vector3(values: whole));
    }
    /// <summary>Writes the emitter's words (<see cref="SdfFrameSampled"/>'s emitter layout).</summary>
    /// <param name="words">The emitter's <see cref="SdfFrameSampled.EmitterWords"/> words.</param>
    /// <param name="count">The particles the emitter generates, at most <see cref="Count"/>.</param>
    /// <param name="first">The emitter's first particle among the frame's.</param>
    /// <param name="shade">The vector of its program's binding in the program's words, or zero for the engine's
    /// response (<see cref="SdfFrameSampled.EmitterShadeWord"/>).</param>
    public void Write(Span<uint> words, int count, int first, uint shade = 0u) {
        var floats = MemoryMarshal.Cast<uint, float>(span: words);

        words.Clear();
        words[SdfFrameSampled.EmitterCountWord] = (uint)count;
        words[SdfFrameSampled.EmitterFirstWord] = (uint)first;
        words[SdfFrameSampled.EmitterShadeWord] = ((Program is null) ? 0u : shade);
        words[SdfFrameSampled.EmitterSeedWord] = Seed;
        words[SdfFrameSampled.EmitterAxisWord] = (uint)FastestAxis;
        words[SdfFrameSampled.EmitterSpreadWord] = (uint)MathF.Round(x: (Math.Clamp(value: SpeedSpread, min: 0f, max: 0.5f) * SdfFrameSampled.EmitterSpeedSteps));
        HalfExtent.CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterExtentWord, length: 3));
        floats[(SdfFrameSampled.EmitterExtentWord + 3)] = Math.Max(val1: Exposure, val2: 0f);
        CellVelocity.CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterVelocityWord, length: 3));
        floats[SdfFrameSampled.EmitterYawWord] = (float.IsFinite(f: Yaw) ? Yaw : 0f);
        floats[(SdfFrameSampled.EmitterVelocityWord + 3)] = Math.Max(val1: Width, val2: 0f);
        Vector3.Max(value1: Scatter, value2: Vector3.Zero).CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterScatterWord, length: 3));
        floats[(SdfFrameSampled.EmitterScatterWord + 3)] = Math.Clamp(value: Fade, min: 1e-3f, max: 1f);
        Vector3.Max(value1: Emission, value2: Vector3.Zero).CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterEmissionWord, length: 3));
        words[SdfFrameSampled.EmitterFlagsWord] = (
            (Lands ? SdfFrameSampled.EmitterLandsFlag : 0u) |
            ((Anchor is null) ? 0u : SdfFrameSampled.EmitterAnchoredFlag) |
            (Accelerates ? SdfFrameSampled.EmitterAcceleratesFlag : 0u)
        );
        (Anchor ?? Vector3.Zero).CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterAnchorWord, length: 3));
        if (Lands && Burst.IsLive) {
            words[SdfFrameSampled.EmitterBurstCountWord] = (uint)Math.Min(val1: Burst.Count, val2: SdfFrameSampled.MaxBurst);
            floats[SdfFrameSampled.EmitterBurstWord] = Burst.Life;
            floats[(SdfFrameSampled.EmitterBurstWord + 1)] = Math.Max(val1: Burst.Speed, val2: 0f);
            floats[(SdfFrameSampled.EmitterBurstWord + 2)] = Math.Clamp(value: Burst.Lift, min: 0f, max: 1f);
            floats[(SdfFrameSampled.EmitterBurstWord + 3)] = Math.Max(val1: Burst.Gravity, val2: 0f);
        }
        floats[(SdfFrameSampled.EmitterEmissionWord + 3)] = (float.IsFinite(f: Phase) ? Math.Clamp(value: Phase, min: -MaxPhase, max: MaxPhase) : 0f);
    }
}
