using System.Numerics;
using Puck.Abstractions.Memory;

namespace Puck.SignedDistance;

/// <summary>The lit path's stylized curvature shading (<c>render.lighting.curvature</c>), which every pass block carries
/// as values: the surface pass reads whether any gain is set, and the views pass shades by them.</summary>
/// <param name="Cavity">The cavity-darkening gain.</param>
/// <param name="Rim">The curvature rim gain.</param>
/// <param name="Ink">The ink outline gain.</param>
/// <param name="InkLow">The curvature magnitude at which the ink outline starts.</param>
/// <param name="InkHigh">The curvature magnitude at which the ink outline saturates.</param>
/// <param name="InkColor">The ink outline's linear RGB color.</param>
public readonly record struct SdfCurvature(float Cavity, float Rim, float Ink, float InkLow, float InkHigh, Vector3 InkColor) {
    /// <summary>The neutral curvature magnitude at which the ink outline saturates when unauthored.</summary>
    public const float DefaultInkHigh = 1f;
    /// <summary>The neutral curvature magnitude at which the ink outline starts when unauthored.</summary>
    public const float DefaultInkLow = 0f;

    /// <summary>Gets the neutral ink outline color when unauthored (black).</summary>
    public static Vector3 DefaultInkColor { get; } = Vector3.Zero;
    /// <summary>Gets the curvature shading an unauthored world renders: every gain zero, unit ink band and black ink.</summary>
    public static SdfCurvature Default { get; } = new(
        Cavity: 0f,
        Ink: 0f,
        InkColor: DefaultInkColor,
        InkHigh: DefaultInkHigh,
        InkLow: DefaultInkLow,
        Rim: 0f
    );
}
/// <summary>
/// A frame's lights table: an arbitrary-length sequence of <see cref="SdfLight"/> records, the stable shadow slots and
/// active handoffs, and the curvature shading the lit path applies. The tables pack the active records into the World-group
/// table the shadow and views passes read (<see cref="Pack"/>), and bin them into <see cref="SdfLightGrid"/> for tile selection.
/// </summary>
public sealed class SdfLights {
    /// <summary>The neutral luminous intensity, in candela, for a point, spot or tube light that authors none: zero.</summary>
    public const float DefaultPointIntensity = 0f;
    /// <summary>The neutral rim falloff exponent when unauthored: one (linear).</summary>
    public const float DefaultRimPower = 1f;
    /// <summary>The neutral illuminance, in lux, for a directional light that authors none: zero.</summary>
    public const float DefaultSunIlluminance = 0f;
    /// <summary>The largest penumbra half-slope a directional light admits; the shadow gather's cone is three times
    /// it and must stay a valid chord.</summary>
    public const float MaxPenumbraSlope = 0.3f;

    private SdfLight[] m_lights = [];

    private int m_count;

    /// <summary>Gets the neutral direction from a surface toward a directional light when unauthored: zenith (+Y).</summary>
    public static Vector3 DefaultSunDirection { get; } = Vector3.UnitY;

    /// <summary>Gets or sets the curvature shading.</summary>
    public SdfCurvature Curvature { get; set; } = SdfCurvature.Default;

    /// <summary>Gets or sets the number of active lights, clamped to non-negative values.</summary>
    public int Count {
        get => m_count;
        set {
            var clamped = Math.Max(val1: 0, val2: value);

            ArrayCapacity.EnsureLength(array: ref m_lights, required: clamped);
            m_count = clamped;
        }
    }
    /// <summary>Gets the active records of the table, <see cref="Count"/> of them.</summary>
    public ReadOnlySpan<SdfLight> Records => m_lights.AsSpan(start: 0, length: m_count);

    /// <summary>Gets the frame's explicit stable owners, policy and active handoffs.</summary>
    public SdfShadowSlots ShadowSlots { get; } = new();

    /// <summary>Gets one light.</summary>
    /// <param name="index">The light's index in the table.</param>
    /// <returns>The light.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="index"/> is outside the table.</exception>
    public SdfLight this[int index] => m_lights[index];

    /// <summary>Gets the frame's key light: the light holding the primary shadow role (<see cref="RoleSlot"/>), or -1 when
    /// no slotted light emits.</summary>
    public int Key => RoleLight(role: SdfShadowSlots.Primary);

    /// <summary>Returns the stable shadow slot that holds a role, derived from the slots' owners and what each emits so no
    /// writer can leave it stale: the primary role goes to the slotted directional light of greatest luminance (its weight
    /// times its colour's luminance), the secondary to the next, ties to the lower slot. A light that emits nothing holds
    /// no role, nor does a vacant slot, a departed light or one that is not directional.</summary>
    /// <param name="role">The role, <see cref="SdfShadowSlots.Primary"/> or <see cref="SdfShadowSlots.Secondary"/>.</param>
    /// <returns>The slot, or -1 when no slot holds the role.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="role"/> is not a role.</exception>
    public int RoleSlot(int role) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: role);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: role, other: SdfShadowSlots.Roles);
        var taken = 0u;
        var slot = -1;

        for (var pass = 0; (pass <= role); pass++) {
            slot = -1;
            var best = 0f;

            for (var candidate = 0; (candidate < ShadowSlots.SlotCount); candidate++) {
                var light = ShadowSlots[candidate];

                if (((taken & (1u << candidate)) != 0u) || (light < 0) || (light >= m_count) || (m_lights[light].Kind != SdfLightKind.Directional)) { continue; }
                var luminance = (m_lights[light].Weight * SdfPhotometry.LuminanceOf(color: m_lights[light].Color));

                if (luminance > best) { best = luminance; slot = candidate; }
            }
            if (slot < 0) { return -1; }
            taken |= (1u << slot);
        }
        return slot;
    }
    /// <summary>Returns the light that holds a shadow role (<see cref="RoleSlot"/>), or -1 when no slot holds it.</summary>
    /// <param name="role">The role, <see cref="SdfShadowSlots.Primary"/> or <see cref="SdfShadowSlots.Secondary"/>.</param>
    /// <returns>The light's index in the table.</returns>
    public int RoleLight(int role) => ((RoleSlot(role: role) is >= 0 and var slot) ? ShadowSlots[slot] : -1);

    // What a point or line light's dynamic slot may be.
    private static string LightSlotRule => $"a point or line light's dynamic slot must be {SdfProgram.NoDynamicTransformSlot} or in [0, {SdfProgram.MaxDynamicTransformSlot}].";

    /// <summary>Copies every record, the count, the shadow slots and the curvature from another table.</summary>
    /// <param name="source">The table to copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <see langword="null"/>.</exception>
    public void CopyFrom(SdfLights source) {
        ArgumentNullException.ThrowIfNull(argument: source);

        ArrayCapacity.EnsureLength(array: ref m_lights, required: source.m_lights.Length);
        source.m_lights.AsSpan().CopyTo(destination: m_lights);
        if (m_lights.Length > source.m_lights.Length) {
            Array.Clear(array: m_lights, index: source.m_lights.Length, length: (m_lights.Length - source.m_lights.Length));
        }
        m_count = source.m_count;
        ShadowSlots.CopyFrom(source: source.ShadowSlots);
        Curvature = source.Curvature;
    }
    /// <summary>Packs the active records into the lights table the kernels read: each record as set, a directional's
    /// direction normalized in double and rounded once (DXC's DXIL backend constant-folds a <c>normalize()</c> while its
    /// SPIR-V backend emits a runtime call; a value the host uploads has no such asymmetry), and a zero directional the
    /// pinned sun's.</summary>
    /// <param name="records">The table, at least <see cref="Count"/> records.</param>
    /// <exception cref="ArgumentException"><paramref name="records"/> holds fewer than <see cref="Count"/>
    /// records.</exception>
    public void Pack(Span<SdfLight> records) {
        if (records.Length < m_count) {
            throw new ArgumentException(
                message: $"The lights table holds {m_count} records; the span holds {records.Length}.",
                paramName: nameof(records)
            );
        }

        for (var index = 0; (index < m_count); index++) {
            var light = m_lights[index];

            if (light.Kind == SdfLightKind.Directional) {
                light.Direction = UnitDirection(direction: light.Direction);
            }

            records[index] = light;
        }
    }
    /// <summary>Sets one light independently of the frame's explicit shadow-slot selection.</summary>
    /// <param name="index">The light's non-negative index in the table.</param>
    /// <param name="light">The light.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is negative, or a point or
    /// line light's <see cref="SdfLight.DynamicSlot"/> is neither <see cref="SdfProgram.NoDynamicTransformSlot"/>
    /// nor a slot in [0, <see cref="SdfProgram.MaxDynamicTransformSlot"/>], or its
    /// <see cref="SdfLight.Bounce"/> is negative or nonfinite.</exception>
    public void Set(int index, SdfLight light) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: index);
        if (
            SdfLight.IsPositional(kind: light.Kind) &&
            (light.DynamicSlot != SdfProgram.NoDynamicTransformSlot) &&
            ((light.DynamicSlot < 0) || (light.DynamicSlot > SdfProgram.MaxDynamicTransformSlot))
        ) {
            throw new ArgumentOutOfRangeException(
                message: $"light {index}'s dynamic slot is {light.DynamicSlot}; {LightSlotRule}",
                paramName: nameof(light)
            );
        }

        if (!float.IsFinite(f: light.Bounce) || (light.Bounce < 0f)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(light), message: $"light {index}'s bounce must be finite and nonnegative.");
        }

        ArrayCapacity.EnsureLength(array: ref m_lights, required: checked(index + 1));
        m_lights[index] = (light with {
            DynamicSlot = (SdfLight.IsPositional(kind: light.Kind) ? light.DynamicSlot : 0),
            Shadows = ((light.Shadows != 0u) ? 1u : 0u),
        });
    }
    /// <summary>Returns a direction normalized in double and rounded once, or the pinned sun's for a zero one: a zero
    /// direction has no Lambert term, the authoring doors refuse one by name, and a frame assembled in code still must
    /// not upload NaNs into every shaded pixel.</summary>
    /// <param name="direction">The direction, any length.</param>
    /// <returns>The unit direction.</returns>
    public static Vector3 UnitDirection(Vector3 direction) {
        double x = direction.X, y = direction.Y, z = direction.Z;
        var length = Math.Sqrt(d: (((x * x) + (y * y)) + (z * z)));

        if (length <= 0d) {
            x = DefaultSunDirection.X; y = DefaultSunDirection.Y; z = DefaultSunDirection.Z;
            length = Math.Sqrt(d: (((x * x) + (y * y)) + (z * z)));
        }

        return new Vector3(
            x: ((float)(x / length)),
            y: ((float)(y / length)),
            z: ((float)(z / length))
        );
    }
}
