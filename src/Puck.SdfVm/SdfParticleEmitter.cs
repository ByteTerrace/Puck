using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Hosting;

namespace Puck.SdfVm;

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
            var rate = (Vector3.Abs(value: Velocity) / Vector3.Max(value1: HalfExtent, value2: new Vector3(value: 1e-6f)));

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

        for (var axis = 0; (axis < 3); axis++) {
            var cell = (2d * HalfExtent[axis]);
            var velocity = ((double)Velocity[axis]);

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
    public void Write(Span<uint> words, int count, int first) {
        var floats = MemoryMarshal.Cast<uint, float>(span: words);

        words.Clear();
        words[SdfFrameSampled.EmitterCountWord] = (uint)count;
        words[SdfFrameSampled.EmitterFirstWord] = (uint)first;
        words[SdfFrameSampled.EmitterSeedWord] = Seed;
        words[SdfFrameSampled.EmitterAxisWord] = (uint)FastestAxis;
        words[SdfFrameSampled.EmitterSpreadWord] = (uint)MathF.Round(x: (Math.Clamp(value: SpeedSpread, min: 0f, max: 0.5f) * SdfFrameSampled.EmitterSpeedSteps));
        HalfExtent.CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterExtentWord, length: 3));
        floats[(SdfFrameSampled.EmitterExtentWord + 3)] = Math.Max(val1: Exposure, val2: 0f);
        Velocity.CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterVelocityWord, length: 3));
        floats[(SdfFrameSampled.EmitterVelocityWord + 3)] = Math.Max(val1: Width, val2: 0f);
        Vector3.Max(value1: Scatter, value2: Vector3.Zero).CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterScatterWord, length: 3));
        floats[(SdfFrameSampled.EmitterScatterWord + 3)] = Math.Clamp(value: Fade, min: 1e-3f, max: 1f);
        Vector3.Max(value1: Emission, value2: Vector3.Zero).CopyTo(destination: floats.Slice(start: SdfFrameSampled.EmitterEmissionWord, length: 3));
        floats[(SdfFrameSampled.EmitterEmissionWord + 3)] = (float.IsFinite(f: Phase) ? Math.Clamp(value: Phase, min: -MaxPhase, max: MaxPhase) : 0f);
    }
}
