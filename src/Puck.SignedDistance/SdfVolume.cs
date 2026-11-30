using System.Numerics;

using Puck.Maths;

namespace Puck.SignedDistance;

/// <summary>The bounded participating medium's density family.</summary>
public enum SdfVolumeKind {
    /// <summary>An advected scalar density field inside a column whose radius and density run along its axis by
    /// <see cref="SdfVolume.Spread"/> and <see cref="SdfVolume.Fade"/>.</summary>
    Flow,
    /// <summary>A bounded, advected cloud with a three-dimensional noise density.</summary>
    Cloud,
}
/// <summary>One ascending local-density threshold and its linear emission color.</summary>
public readonly record struct SdfDensityStop(float Density, Vector3 Color);
/// <summary>A bounded participating medium, separate from the distance-field tape. Position and Rotation are
/// relative to DynamicSlot, or world space for <see cref="SdfProgram.NoDynamicTransformSlot"/>. A flow column runs
/// from the box's +Y face toward -Y along Axis: its Gaussian radius runs from Width at the mouth to Width times Spread at
/// the far end (zero tapers to a point, one keeps a straight column, more widens a cone), and its density falls by the
/// remaining axial share raised to Fade (zero holds it, one falls linearly to nothing). A cloud fills an ellipsoidal
/// envelope inside the box. NoiseScale is either kind's noise-cell size in world units; null uses Width
/// (<see cref="NoiseCell"/>), so a flow narrower than its noise stays continuous. NoiseDepth, in [0, 1], is the share
/// of a flow's density its noise modulates: one multiplies by the noise, zero leaves a smooth column whose density peaks
/// at one on the axis at the mouth, where the ramp's top stop colours a core. Ramp contains one to four ascending density stops, evaluated at each sample before integration.
/// PulseAmplitude is in [0, 1]; PulseFrequency is cycles per second. IntensityLane selects a render lane
/// (<see cref="SdfLanes"/>), or null for constant gain; the lane's value, never below zero, scales the medium's emission
/// and its extinction, so a gain of zero is a medium that is not there, and a slot lane on a static volume reads zero. Seed preserves all 32 bits.
/// Coverage is in [0, 1]; Softness is the cloud density transition width in (0, 1]. Scatter, in [0, 1], is the
/// share of each sample's extinction that scatters the light-casting bodies' light toward the eye (its single-scattering
/// albedo, by the phase of <see cref="ScatterAnisotropy"/>, through the sky block's air lights); zero scatters none, and
/// the medium shows only its ramp's emission.</summary>
public readonly record struct SdfVolume(SdfVolumeKind Kind, Vector3 Position, Quaternion Rotation, Vector3 HalfExtent,
    int DynamicSlot, float Axis, float Width, float Speed, uint Seed, int Steps, IReadOnlyList<SdfDensityStop> Ramp,
    float Intensity, float Extinction, float PulseAmplitude = 0f, float PulseFrequency = 0f, int? IntensityLane = null,
    float Coverage = 0.55f, float Softness = 0.18f, float Scatter = 0f, float Spread = 0f, float Fade = 1f,
    float? NoiseScale = null, float NoiseDepth = 1f) {
    /// <summary>The Henyey-Greenstein anisotropy a bounded medium scatters the bodies' light by: mildly forward, as a
    /// cloud's droplets scatter. SdfRenderHlsl generates it into the kernels as <c>SDF_VOLUME_SCATTER_ANISOTROPY</c>, read by
    /// <c>shade/shade-volumes.hlsli</c>.</summary>
    public const float ScatterAnisotropy = 0.3f;
    /// <summary>The lattice period, in noise cells, of the time-advected noise the bounded media and the sky's cloud layer
    /// read: their lattice cells wrap to it before they are hashed (<c>SDF_NOISE_PERIOD_CELLS</c>), so an advection
    /// offset reduced by it joins without a seam however long the clock runs.</summary>
    public const int NoisePeriodCells = 4096;
    /// <summary>The share of a cloud's <see cref="Speed"/> it drifts along its local Z axis while it drifts at the full
    /// speed along X, so its advection is not axis-aligned.</summary>
    public const double CloudDriftZ = 0.21d;
    /// <summary>The largest admitted integration step count.</summary>
    public const int MaxSteps = 64;
    /// <summary>The smallest admitted integration step count.</summary>
    public const int MinSteps = 8;
    /// <summary>The packed float4 stride, paired with shade-volumes.hlsli through the generated
    /// <c>SDF_VOLUME_VECTORS_PER_ENTRY</c>.</summary>
    public const int VectorsPerEntry = 12;

    /// <summary>Gets the noise-cell size in world units: <see cref="NoiseScale"/>, else <see cref="Width"/>.</summary>
    public float NoiseCell => (NoiseScale ?? Width);

    /// <summary>Refuses invalid engine inputs before they reach the GPU.</summary>
    public void Validate(int dynamicTransformCount) {
        static bool Finite(Vector3 v) => VectorFunctions.IsFinite(vector: v);
        static bool NonNegative(float v) => SdfMaterialLayers.NonNegative(v: v);
        if (
            ((Kind != SdfVolumeKind.Flow) && (Kind != SdfVolumeKind.Cloud)) ||
            !Finite(v: Position) ||
            !Finite(v: HalfExtent) ||
            (HalfExtent.X <= 0f) ||
            (HalfExtent.Y <= 0f) ||
            (HalfExtent.Z <= 0f) ||
            !float.IsFinite(f: Rotation.LengthSquared()) ||
            (Rotation.LengthSquared() < 1e-12f) ||
            (DynamicSlot < SdfProgram.NoDynamicTransformSlot) ||
            (DynamicSlot >= dynamicTransformCount) ||
            !NonNegative(v: Axis) ||
            (Axis == 0f) ||
            !NonNegative(v: Width) ||
            (Width == 0f) ||
            !float.IsFinite(f: Speed) ||
            (Steps < MinSteps) ||
            (Steps > MaxSteps) ||
            !NonNegative(v: Intensity) ||
            !NonNegative(v: Extinction) ||
            !NonNegative(v: PulseAmplitude) ||
            (PulseAmplitude > 1f) ||
            !NonNegative(v: PulseFrequency) ||
            !SdfLanes.IsLane(lane: IntensityLane) ||
            (Ramp is not { Count: >= 1 and <= 4 }) ||
            !NonNegative(v: Coverage) ||
            (Coverage > 1f) ||
            !NonNegative(v: Softness) ||
            (Softness == 0f) ||
            (Softness > 1f) ||
            !NonNegative(v: Scatter) ||
            (Scatter > 1f) ||
            !NonNegative(v: Spread) ||
            !NonNegative(v: Fade) ||
            ((NoiseScale is { } noiseScale) && (!NonNegative(v: noiseScale) || (noiseScale == 0f))) ||
            !NonNegative(v: NoiseDepth) ||
            (NoiseDepth > 1f)
        ) {
            throw new ArgumentOutOfRangeException(
                nameof(SdfVolume),
                "Invalid bounded volume controls, frame, lane, or ramp."
            );
        }
        var previous = -1f;

        for (var index = 0; (index < Ramp.Count); index++) {
            var stop = Ramp[index];

            if (
                !NonNegative(v: stop.Density) ||
                (stop.Density > 1f) ||
                (stop.Density <= previous) ||
                !Finite(v: stop.Color) ||
                (stop.Color.X < 0f) ||
                (stop.Color.Y < 0f) ||
                (stop.Color.Z < 0f)
            ) {
                throw new ArgumentOutOfRangeException(
                    nameof(Ramp),
                    "Density stops must increase in [0, 1] with finite non-negative colors."
                );
            }
            previous = stop.Density;
        }
    }
}
