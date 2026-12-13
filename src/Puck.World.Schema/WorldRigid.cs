using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Motion;

namespace Puck.World;

/// <summary>A kit's rigid-dynamics facet: authoring a body as a passive rigid entity — a billiard ball, a bowling
/// pin, a movable token — rather than a locomotion-driven avatar. Presence is the whole switch: a kit authoring this
/// hands its body's integration to the rigid solver instead of the grounded/free motion program, so <see cref="Mass"/>,
/// <see cref="Restitution"/>, <see cref="Friction"/>, <see cref="RollingResistance"/>, <see cref="LinearDamping"/> and
/// <see cref="AngularDamping"/> are the WHOLE authored physics — nothing here is a C# constant. Mass and inertia derive
/// from <see cref="WorldKit.Collider"/> (one sphere, capsule, box or ellipsoid volume, including a creation's single
/// primitive) and <see cref="Mass"/> through <see cref="FixedMassProperties"/>, so
/// authoring only the mass, never the density or the tensor, keeps the derived-limits rule: the SHAPE decides how mass
/// distributes, the author decides only how much of it there is.</summary>
/// <param name="Mass">The body's mass, in the same units <c>gravity.attractors</c> masses use. Must be strictly
/// positive after fixed-point compilation and yield representable room-scale mass/inertia properties — a rigid body
/// with no compiled mass is not a rigid body, it is a decoration.</param>
/// <param name="Restitution">The coefficient of restitution against the static world and against another rigid body,
/// in <c>[0, 1]</c>. Zero (the default) is a dead-stop collision; one is a lossless bounce.</param>
/// <param name="Friction">The Coulomb friction coefficient at a contact point, against the static world and — as
/// the pair's average — against another rigid body: the tangential (slip) impulse the contact solver applies is
/// clamped to this times the contact's own normal impulse magnitude, coupled through the body's own inertia rather
/// than decaying linear and angular velocity independently. Applied only while in contact, so it never slows a
/// free-flying body. Non-negative (a coefficient over 1 is physically ordinary); zero (the default) is
/// frictionless.</param>
/// <param name="RollingResistance">The rolling-resistance lever, in metres at scale one: each contact point resists the
/// body's rolling (its angular velocity about the axes tangent to the surface, relative to what it touches) with a
/// torque of at most this lever times the point's normal force, so a rolling ball or a rocking disc settles instead of
/// rolling forever, and a heavier load resists more. It scales with the body like its collider, against another rigid
/// body the pair's average applies. It is also the patch radius bounding torsional resistance about the contact normal,
/// so a body spun on a curved point settles too. Non-negative; zero (the default)
/// applies none.</param>
/// <param name="LinearDamping">The linear-velocity decay rate, per second — applied as <c>(1 - rate·dt)</c> each
/// tick, so the same authored value decays velocity the same way whatever the world's simulation rate. Non-negative;
/// zero (the default) applies none.</param>
/// <param name="AngularDamping">The angular-velocity decay rate, per second, on the same terms as
/// <see cref="LinearDamping"/>. Non-negative; zero (the default) applies none.</param>
/// <param name="Strike">Whether the body strikes while it flies (<see cref="WorldRigidStrike"/>), or
/// <see langword="null"/> (the default) for a body that meets nothing however fast it moves.</param>
public sealed record WorldRigid(float Mass, float Restitution = 0f, float Friction = 0f, float RollingResistance = 0f, float LinearDamping = 0f, float AngularDamping = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldRigidStrike? Strike = null);
/// <summary>A rigid body's strike while it flies: from the tick its centre moves faster than <see cref="Speed"/> to the
/// tick it moves no faster, it is a striker of the population's strike stage, the same stage and the same
/// <c>forEach: strikes()</c> meetings a kit's strike makes. It meets a body as a sphere of its collider's bounding
/// radius about its centre of mass, moving the path its velocity held as the tick began, and meets each body once a
/// flight. The body that threw it (the carrier a <c>releaseCarried</c> launched it from, or the body whose facing an
/// <c>applyRigidImpulse</c> sent it along) is the meeting's striker and is never met by it; a flight nothing threw
/// strikes as the body itself. What a meeting does is the world's rules'.</summary>
/// <param name="Name">The strike's name, which a rule's <c>strike(each, name, &lt;name&gt;)</c> reads.</param>
/// <param name="Speed">The speed, in metres a second, the body's centre must exceed to strike. Non-negative.</param>
public sealed record WorldRigidStrike(
    [property: DocumentText("a strike name")] string Name,
    [property: DocumentUnit("m/s")] float Speed
);
/// <summary>The one-time fixed-point compilation of a kit's <see cref="WorldRigid"/> facet: derived mass/inertia
/// (via <see cref="FixedMassProperties"/>, from the kit's own compiled collider) already inverted at
/// <see cref="Scales"/>, the collider's own centre-of-mass offset from the body's root (the same offset every
/// collider volume already carries — a sphere/capsule/box rests on the body root, so its solved centre sits above
/// it), and a conservative bounding radius the substep-count derivation reads. <see cref="Flight"/> is the compiled
/// <see cref="WorldRigid.Strike"/>: the strike the body holds while it flies, a sphere at the body's own centre for the
/// whole of a window that never closes, and <see cref="FlightSpeed"/> the speed it flies past.</summary>
public readonly record struct FixedWorldRigid(
    FixedQ4816 Mass,
    long InverseMassRaw,
    long InverseInertiaXX,
    long InverseInertiaYY,
    long InverseInertiaZZ,
    FixedQ4816 Restitution,
    FixedQ4816 Friction,
    FixedQ4816 RollingResistance,
    FixedQ4816 LinearDamping,
    FixedQ4816 AngularDamping,
    FixedVector3 CenterOffset,
    FixedQ4816 BoundingRadius,
    FixedStrike? Flight = null,
    FixedQ4816 FlightSpeed = default,
    long InverseInertiaXY = 0L,
    long InverseInertiaXZ = 0L,
    long InverseInertiaYZ = 0L
) {
    /// <summary>Where mass/inertia reciprocals are placed — the library's own room-scale placement, which comfortably
    /// covers the census this engine's worlds author (roughly 0.05..50 units of mass at metre scale).</summary>
    public static FixedRigidScales Scales => FixedRigidScales.RoomScale;

    /// <summary>The engine ticks a flight's strike window stays open: as long as a signed clock reaches, so it closes
    /// only when the flight ends.</summary>
    public const ulong FlightWindowTicks = long.MaxValue;

    private const int InertiaFractionBitCount = 32;
    private const int MassFractionBitCount = 32;

    /// <summary>Compiles an authored <see cref="WorldRigid"/> facet against its kit's already-compiled collider.
    /// Validation (<see cref="WorldDefinitionValidator"/>) has already proved that the derived room-scale mass
    /// properties are representable by the time this runs.</summary>
    /// <param name="rigid">The authored facet.</param>
    /// <param name="collider">The kit's own compiled collider (<c>1..WorldCollider.MaxVolumes</c> convex volumes).
    /// Overlapping compound volumes are summed independently without boolean subtraction.</param>
    /// <exception cref="InvalidOperationException">The caller bypassed document validation and the derived mass
    /// properties are not representable at <see cref="Scales"/>.</exception>
    public static FixedWorldRigid Compile(WorldRigid rigid, FixedWorldCollider collider) {
        if (!TryCompile(
            collider: collider,
            compiled: out var compiled,
            reason: out var reason,
            rigid: rigid
        )) {
            throw new InvalidOperationException(message: reason);
        }

        return compiled;
    }
    /// <summary>Attempts the fixed-point mass-property derivation without throwing, so the document validator can
    /// refuse values whose authored primitives or mass leave the engine's room-scale representation.</summary>
    /// <param name="rigid">The authored facet.</param>
    /// <param name="collider">The kit's compiled collider (<c>1..WorldCollider.MaxVolumes</c> convex volumes).</param>
    /// <param name="compiled">The compiled facet on success; otherwise the default value.</param>
    /// <param name="reason">The named representation failure; empty on success.</param>
    /// <returns><see langword="true"/> exactly when every derived mass property is representable.</returns>
    public static bool TryCompile(WorldRigid rigid, FixedWorldCollider collider, out FixedWorldRigid compiled, out string reason) {
        compiled = default;

        if ((collider.Volumes.Length == 0) || (collider.Volumes.Length > WorldCollider.MaxVolumes)) {
            reason = $"A rigid kit requires between 1 and {WorldCollider.MaxVolumes} collider volumes.";
            return false;
        }

        var fixedMaximum = ((double)FixedQ4816.MaxValue);

        if (
            !float.IsFinite(f: rigid.Mass) ||
            !float.IsFinite(f: rigid.Restitution) ||
            !float.IsFinite(f: rigid.Friction) ||
            !float.IsFinite(f: rigid.RollingResistance) ||
            !float.IsFinite(f: rigid.LinearDamping) ||
            !float.IsFinite(f: rigid.AngularDamping) ||
            (Math.Abs(value: rigid.Mass) > fixedMaximum) ||
            (Math.Abs(value: rigid.Restitution) > fixedMaximum) ||
            (Math.Abs(value: rigid.Friction) > fixedMaximum) ||
            (Math.Abs(value: rigid.RollingResistance) > fixedMaximum) ||
            (Math.Abs(value: rigid.LinearDamping) > fixedMaximum) ||
            (Math.Abs(value: rigid.AngularDamping) > fixedMaximum)
        ) {
            reason = "A rigid kit's authored coefficients leave the engine's fixed-point representation.";
            return false;
        }

        var volume = collider.Volumes[0];
        var tiltedSingleCapsule = ((collider.Volumes.Length == 1) &&
            (volume.Kind == FixedBodyColliderKind.Capsule) &&
            ((volume.Endpoint.X != volume.Center.X) || (volume.Endpoint.Z != volume.Center.Z)));

        if ((collider.Volumes.Length > 1) || tiltedSingleCapsule) {
            return TryCompileCompound(
                rigid: rigid,
                collider: collider,
                fixedMaximum: fixedMaximum,
                compiled: out compiled,
                reason: out reason
            );
        }

        // FixedMassProperties' own volume kernels are internal to Puck.Maths, so density is instead solved
        // backwards from a UNIT-density body: every Try<Shape>Body formula is exactly linear in density, so the
        // unit-density mass equals the shape's volume at MassFractionBitCount, and scaling the unit-density inertia
        // by (targetMass / unitMass) is the identical result TryXxxBody would report at the solved density —
        // computed once instead of twice.
        const long UnitDensity = (1L << MassFractionBitCount);
        long unitMass, unitIxx, unitIyy, unitIzz;
        var unitInertiaFractionBits = InertiaFractionBitCount;
        FixedVector3 centerOffset;
        FixedQ4816 boundingRadius;

        switch (volume.Kind) {
            case FixedBodyColliderKind.Sphere: {
                    if (!FixedMassProperties.TrySphereBody(
                        density: UnitDensity,
                        fractionBitsDensity: MassFractionBitCount,
                        radius: volume.Radius.Value,
                        fractionBitsLength: FixedQ4816.FractionBitCount,
                        fractionBitsMass: MassFractionBitCount,
                        fractionBitsInertia: InertiaFractionBitCount,
                        mass: out unitMass,
                        inertia: out var inertia
                    )) {
                        reason = "A rigid sphere's mass properties are not representable.";
                        return false;
                    }

                    unitIxx = inertia;
                    unitIyy = inertia;
                    unitIzz = inertia;
                    centerOffset = volume.Center;
                    boundingRadius = volume.Radius;
                    break;
                }
            case FixedBodyColliderKind.Capsule: {
                    var segment = (volume.Endpoint - volume.Center);
                    var centerDistance = segment.Length;

                    if (!FixedMassProperties.TryCapsuleBody(
                        density: UnitDensity,
                        fractionBitsDensity: MassFractionBitCount,
                        radius: volume.Radius.Value,
                        centerDistance: centerDistance.Value,
                        fractionBitsLength: FixedQ4816.FractionBitCount,
                        fractionBitsMass: MassFractionBitCount,
                        fractionBitsInertia: InertiaFractionBitCount,
                        mass: out unitMass,
                        axial: out var axial,
                        perpendicular: out var perpendicular
                    )) {
                        reason = "A rigid capsule's mass properties are not representable.";
                        return false;
                    }

                    // The capsule collider's own axis is world/body Y (see FixedWorldCollider.Compile); the mass kernel
                    // derives about its own Y axis too, so axial maps straight to Y and perpendicular to X/Z.
                    unitIxx = perpendicular;
                    unitIyy = axial;
                    unitIzz = perpendicular;
                    centerOffset = (volume.Center + (segment / FixedQ4816.FromInteger(value: 2L)));
                    boundingRadius = (volume.Radius + (centerDistance / FixedQ4816.FromInteger(value: 2L)));
                    break;
                }
            case FixedBodyColliderKind.Ellipsoid:
            case FixedBodyColliderKind.Box: {
                    // At a fixed mass an ellipsoid's diagonal moments are 3/5 of a box's with the same
                    // radii. Keep extra bits in the unit-density moments before the mass scaling; small
                    // round bodies otherwise lose much of their inertia to the unit-density Q32 grid.
                    var ellipsoid = (volume.Kind == FixedBodyColliderKind.Ellipsoid);
                    var massRadii = volume.HalfExtents;

                    if (ellipsoid && !TryPrincipalEllipsoidRadii(radii: out massRadii, volume: volume)) {
                        reason = "A rigid ellipsoid's creation-local rotation does not align its principal inertia axes with the body; rotate the body instead of the primitive.";
                        return false;
                    }
                    if (ellipsoid) { unitInertiaFractionBits = 48; }
                    if (!FixedMassProperties.TryBoxBody(
                        density: UnitDensity,
                        fractionBitsDensity: MassFractionBitCount,
                        halfX: massRadii.X.Value,
                        halfY: massRadii.Y.Value,
                        halfZ: massRadii.Z.Value,
                        fractionBitsLength: FixedQ4816.FractionBitCount,
                        fractionBitsMass: MassFractionBitCount,
                        fractionBitsInertia: unitInertiaFractionBits,
                        mass: out unitMass,
                        ixx: out unitIxx,
                        iyy: out unitIyy,
                        izz: out unitIzz
                    )) {
                        reason = "A rigid box or ellipsoid's mass properties are not representable.";
                        return false;
                    }

                    if (ellipsoid) {
                        unitIxx = ((long)((((Int128)unitIxx) * 3) / 5));
                        unitIyy = ((long)((((Int128)unitIyy) * 3) / 5));
                        unitIzz = ((long)((((Int128)unitIzz) * 3) / 5));
                    }

                    centerOffset = volume.Center;
                    boundingRadius = (ellipsoid ? FixedQ4816.Max(x: volume.HalfExtents.X,
                        y: FixedQ4816.Max(x: volume.HalfExtents.Y, y: volume.HalfExtents.Z)) : volume.HalfExtents.Length);
                    break;
                }
            case FixedBodyColliderKind.Polyhedron: {
                    // Sharp polyhedron mass and isotropic inertia at unit density (edge rounding is omitted from inertia).
                    var radiusDouble = (double)volume.HalfExtents.X;
                    var unitVolume = (FixedPolyhedra.VolumeCoefficient(solid: volume.Solid) * ((radiusDouble * radiusDouble) * radiusDouble));
                    var unitInertia = ((FixedPolyhedra.InertiaCoefficient(solid: volume.Solid) * unitVolume) * (radiusDouble * radiusDouble));
                    var unitMassDouble = (unitVolume * (1L << MassFractionBitCount));
                    unitInertiaFractionBits = 48;
                    var unitInertiaDouble = (unitInertia * (1L << 48));

                    if (
                        !double.IsFinite(d: unitMassDouble) ||
                        !double.IsFinite(d: unitInertiaDouble) ||
                        (unitMassDouble < 1.0) ||
                        (unitInertiaDouble < 1.0) ||
                        (unitMassDouble >= long.MaxValue) ||
                        (unitInertiaDouble >= long.MaxValue)
                    ) {
                        reason = "A rigid polyhedron's mass properties are not representable.";
                        return false;
                    }

                    unitMass = (long)Math.Round(a: unitMassDouble);
                    unitIxx = (long)Math.Round(a: unitInertiaDouble);
                    unitIyy = unitIxx;
                    unitIzz = unitIxx;
                    centerOffset = volume.Center;
                    boundingRadius = volume.HalfExtents.X;
                    break;
                }
            default:
                reason = $"A rigid kit's collider kind '{volume.Kind}' has no closed-form mass properties.";
                return false;
        }

        // targetMass/unitMass at MassFractionBitCount, then each unit-density inertia component scaled by that
        // ratio — the same result density = targetMass/unitMass fed back into TryXxxBody would produce, since every
        // formula above is linear in density.
        var targetMass = FixedQ4816.FromDouble(value: rigid.Mass);
        const int MassScaleShift = (MassFractionBitCount - FixedQ4816.FractionBitCount);

        if (
            (targetMass <= FixedQ4816.Zero) ||
            (targetMass.Value > (long.MaxValue >> MassScaleShift))
        ) {
            reason = "A rigid kit's authored mass is not representable at the engine's mass scale.";
            return false;
        }

        var targetMassRaw = (targetMass.Value << MassScaleShift);

        if (
            !FusedArithmetic.TryScaledReciprocal(
            fractionBitsIn: MassFractionBitCount,
            fractionBitsOut: MassFractionBitCount,
            result: out var inverseUnitMass,
            value: unitMass
        ) ||
            !FusedArithmetic.TryMixedScaleProduct(
            a: targetMassRaw,
            b: inverseUnitMass,
            fractionBitsA: MassFractionBitCount,
            fractionBitsB: MassFractionBitCount,
            fractionBitsOut: MassFractionBitCount,
            result: out var massRatio
        ) ||
            !FusedArithmetic.TryMixedScaleProduct(
            a: unitIxx,
            b: massRatio,
            fractionBitsA: unitInertiaFractionBits,
            fractionBitsB: MassFractionBitCount,
            fractionBitsOut: InertiaFractionBitCount,
            result: out var ixx
        ) ||
            !FusedArithmetic.TryMixedScaleProduct(
            a: unitIyy,
            b: massRatio,
            fractionBitsA: unitInertiaFractionBits,
            fractionBitsB: MassFractionBitCount,
            fractionBitsOut: InertiaFractionBitCount,
            result: out var iyy
        ) ||
            !FusedArithmetic.TryMixedScaleProduct(
            a: unitIzz,
            b: massRatio,
            fractionBitsA: unitInertiaFractionBits,
            fractionBitsB: MassFractionBitCount,
            fractionBitsOut: InertiaFractionBitCount,
            result: out var izz
        )
        ) {
            reason = "A rigid kit's mass/inertia scaling is not representable.";
            return false;
        }

        var mass = targetMassRaw;

        if (
            !FixedMassProperties.TryInvertMass(
            mass: mass,
            fractionBitsMass: MassFractionBitCount,
            fractionBitsOut: Scales.InverseMass,
            inverseMass: out var inverseMass
        ) ||
            !FixedMassProperties.TryInvertInertia(
            ixx: ixx,
            iyy: iyy,
            izz: izz,
            ixy: 0L,
            ixz: 0L,
            iyz: 0L,
            fractionBitsInertia: InertiaFractionBitCount,
            fractionBitsOut: Scales.InverseInertia,
            invXX: out var invXX,
            invYY: out var invYY,
            invZZ: out var invZZ,
            invXY: out _,
            invXZ: out _,
            invYZ: out _
        )
        ) {
            reason = "A rigid kit's inverse mass/inertia is not representable at the engine's room-scale placement.";
            return false;
        }

        FixedStrike? flight = null;
        var flightSpeed = FixedQ4816.Zero;

        if (rigid.Strike is { } strike) {
            if (string.IsNullOrWhiteSpace(value: strike.Name) || !float.IsFinite(f: strike.Speed) || (strike.Speed < 0f) || (strike.Speed > fixedMaximum)) {
                reason = "A rigid kit's strike names no strike or flies past a speed that is not a non-negative fixed-point number.";
                return false;
            }

            flightSpeed = FixedQ4816.FromDouble(value: strike.Speed);
            flight = new FixedStrike(
                ActiveTicks: FlightWindowTicks,
                Arc: FixedVector3.Zero,
                Curve: BodyMotionCurve.Linear,
                From: FixedVector3.Zero,
                Name: strike.Name,
                Radius: boundingRadius,
                StartupTicks: 0UL,
                To: FixedVector3.Zero,
                Yaw: FixedQ4816.Zero
            );
        }

        compiled = new FixedWorldRigid(
            Flight: flight,
            FlightSpeed: flightSpeed,
            Mass: targetMass,
            InverseMassRaw: inverseMass,
            InverseInertiaXX: invXX,
            InverseInertiaYY: invYY,
            InverseInertiaZZ: invZZ,
            Restitution: FixedQ4816.FromDouble(value: rigid.Restitution),
            Friction: FixedQ4816.FromDouble(value: rigid.Friction),
            RollingResistance: FixedQ4816.FromDouble(value: rigid.RollingResistance),
            LinearDamping: FixedQ4816.FromDouble(value: rigid.LinearDamping),
            AngularDamping: FixedQ4816.FromDouble(value: rigid.AngularDamping),
            CenterOffset: centerOffset,
            BoundingRadius: boundingRadius
        );
        reason = "";
        return true;
    }

    // Overlapping volumes are summed independently without boolean subtraction, so overlapping regions count twice.
    private static bool TryCompileCompound(WorldRigid rigid, FixedWorldCollider collider, double fixedMaximum, out FixedWorldRigid compiled, out string reason) {
        compiled = default;

        var targetMass = FixedQ4816.FromDouble(value: rigid.Mass);
        const int MassScaleShift = (MassFractionBitCount - FixedQ4816.FractionBitCount);

        if (
            (targetMass <= FixedQ4816.Zero) ||
            (targetMass.Value > (long.MaxValue >> MassScaleShift))
        ) {
            reason = "A rigid kit's authored mass is not representable at the engine's mass scale.";
            return false;
        }

        var count = collider.Volumes.Length;
        Span<double> vols = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> cx = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> cy = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> cz = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> lxx = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> lyy = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> lzz = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> lxy = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> lxz = stackalloc double[WorldCollider.MaxVolumes];
        Span<double> lyz = stackalloc double[WorldCollider.MaxVolumes];

        var totalVolume = 0.0;
        var sumCx = 0.0;
        var sumCy = 0.0;
        var sumCz = 0.0;

        for (var i = 0; (i < count); i++) {
            ref readonly var v = ref collider.Volumes[i];

            if (!TryUnitDensityVolumeTensor(
                volume: in v,
                unitVolume: out vols[i],
                centroidX: out cx[i],
                centroidY: out cy[i],
                centroidZ: out cz[i],
                ixx: out lxx[i],
                iyy: out lyy[i],
                izz: out lzz[i],
                ixy: out lxy[i],
                ixz: out lxz[i],
                iyz: out lyz[i]
            )) {
                reason = "A rigid compound volume has non-positive or unknown mass properties.";
                return false;
            }

            totalVolume += vols[i];
            sumCx += (vols[i] * cx[i]);
            sumCy += (vols[i] * cy[i]);
            sumCz += (vols[i] * cz[i]);
        }

        if (!double.IsFinite(d: totalVolume) || (totalVolume <= 0.0)) {
            reason = "A rigid compound collider has non-positive total volume.";
            return false;
        }

        var comX = (sumCx / totalVolume);
        var comY = (sumCy / totalVolume);
        var comZ = (sumCz / totalVolume);
        var massD = (double)targetMass;
        var density = (massD / totalVolume);

        var ixx = 0.0;
        var iyy = 0.0;
        var izz = 0.0;
        var ixy = 0.0;
        var ixz = 0.0;
        var iyz = 0.0;
        var maxRadius = 0.0;

        for (var i = 0; (i < count); i++) {
            ref readonly var v = ref collider.Volumes[i];
            var m = (density * vols[i]);
            var dx = (cx[i] - comX);
            var dy = (cy[i] - comY);
            var dz = (cz[i] - comZ);
            var rSq = (((dx * dx) + (dy * dy)) + (dz * dz));

            ixx += ((density * lxx[i]) + (m * (rSq - (dx * dx))));
            iyy += ((density * lyy[i]) + (m * (rSq - (dy * dy))));
            izz += ((density * lzz[i]) + (m * (rSq - (dz * dz))));
            ixy += ((density * lxy[i]) - (m * (dx * dy)));
            ixz += ((density * lxz[i]) - (m * (dx * dz)));
            iyz += ((density * lyz[i]) - (m * (dy * dz)));

            var boundR = VolumeBoundingRadiusAboutCom(volume: in v, comX: comX, comY: comY, comZ: comZ);

            if (boundR > maxRadius) {
                maxRadius = boundR;
            }
        }

        // Invert symmetric positive-definite 3x3 inertia tensor.
        var cxx = ((iyy * izz) - (iyz * iyz));
        var cxy = ((ixz * iyz) - (ixy * izz));
        var cxz = ((ixy * iyz) - (ixz * iyy));
        var cyy = ((ixx * izz) - (ixz * ixz));
        var cyz = ((ixy * ixz) - (ixx * iyz));
        var czz = ((ixx * iyy) - (ixy * ixy));
        var det = (((ixx * cxx) + (ixy * cxy)) + (ixz * cxz));

        if (!double.IsFinite(d: det) || (ixx <= 0.0) || (czz <= 0.0) || (det <= 0.0)) {
            reason = "A rigid compound collider's inertia tensor is degenerate or non-positive-definite.";
            return false;
        }

        var invMassScale = ((double)(1L << Scales.InverseMass));
        var invInertiaScale = ((double)(1L << Scales.InverseInertia));

        if (
            !TryQuantizeInverse(value: ((1.0 / massD) * invMassScale), result: out var inverseMass) || (inverseMass <= 0L) ||
            !TryQuantizeInverse(value: ((cxx / det) * invInertiaScale), result: out var invXX) || (invXX <= 0L) ||
            !TryQuantizeInverse(value: ((cyy / det) * invInertiaScale), result: out var invYY) || (invYY <= 0L) ||
            !TryQuantizeInverse(value: ((czz / det) * invInertiaScale), result: out var invZZ) || (invZZ <= 0L) ||
            !TryQuantizeInverse(value: ((cxy / det) * invInertiaScale), result: out var invXY) ||
            !TryQuantizeInverse(value: ((cxz / det) * invInertiaScale), result: out var invXZ) ||
            !TryQuantizeInverse(value: ((cyz / det) * invInertiaScale), result: out var invYZ)
        ) {
            reason = "A rigid compound kit's inverse mass/inertia is not representable at the engine's room-scale placement.";
            return false;
        }

        if (!double.IsFinite(d: comX) || !double.IsFinite(d: comY) || !double.IsFinite(d: comZ) ||
            !double.IsFinite(d: maxRadius) || (maxRadius > fixedMaximum)) {
            reason = "A rigid compound kit's centre offset or bounding radius leaves the engine's fixed-point representation.";
            return false;
        }

        var centerOffset = new FixedVector3(
            X: FixedQ4816.FromDouble(value: comX),
            Y: FixedQ4816.FromDouble(value: comY),
            Z: FixedQ4816.FromDouble(value: comZ)
        );
        var boundingRadius = FixedQ4816.FromDouble(value: maxRadius);

        FixedStrike? flight = null;
        var flightSpeed = FixedQ4816.Zero;

        if (rigid.Strike is { } strike) {
            if (string.IsNullOrWhiteSpace(value: strike.Name) || !float.IsFinite(f: strike.Speed) || (strike.Speed < 0f) || (strike.Speed > fixedMaximum)) {
                reason = "A rigid kit's strike names no strike or flies past a speed that is not a non-negative fixed-point number.";
                return false;
            }

            flightSpeed = FixedQ4816.FromDouble(value: strike.Speed);
            flight = new FixedStrike(
                ActiveTicks: FlightWindowTicks,
                Arc: FixedVector3.Zero,
                Curve: BodyMotionCurve.Linear,
                From: FixedVector3.Zero,
                Name: strike.Name,
                Radius: boundingRadius,
                StartupTicks: 0UL,
                To: FixedVector3.Zero,
                Yaw: FixedQ4816.Zero
            );
        }

        compiled = new FixedWorldRigid(
            Flight: flight,
            FlightSpeed: flightSpeed,
            Mass: targetMass,
            InverseMassRaw: inverseMass,
            InverseInertiaXX: invXX,
            InverseInertiaYY: invYY,
            InverseInertiaZZ: invZZ,
            Restitution: FixedQ4816.FromDouble(value: rigid.Restitution),
            Friction: FixedQ4816.FromDouble(value: rigid.Friction),
            RollingResistance: FixedQ4816.FromDouble(value: rigid.RollingResistance),
            LinearDamping: FixedQ4816.FromDouble(value: rigid.LinearDamping),
            AngularDamping: FixedQ4816.FromDouble(value: rigid.AngularDamping),
            CenterOffset: centerOffset,
            BoundingRadius: boundingRadius,
            InverseInertiaXY: invXY,
            InverseInertiaXZ: invXZ,
            InverseInertiaYZ: invYZ
        );
        reason = "";
        return true;

        static bool TryQuantizeInverse(double value, out long result) {
            var rounded = Math.Round(a: value);

            if (!double.IsFinite(d: rounded) || (rounded >= long.MaxValue) || (rounded <= long.MinValue)) {
                result = 0L;
                return false;
            }

            result = (long)rounded;
            return true;
        }
    }

    private static bool TryUnitDensityVolumeTensor(
        in FixedBodyColliderVolume volume,
        out double unitVolume,
        out double centroidX,
        out double centroidY,
        out double centroidZ,
        out double ixx,
        out double iyy,
        out double izz,
        out double ixy,
        out double ixz,
        out double iyz
    ) {
        unitVolume = 0.0;
        centroidX = (double)volume.Center.X;
        centroidY = (double)volume.Center.Y;
        centroidZ = (double)volume.Center.Z;
        ixx = 0.0;
        iyy = 0.0;
        izz = 0.0;
        ixy = 0.0;
        ixz = 0.0;
        iyz = 0.0;

        switch (volume.Kind) {
            case FixedBodyColliderKind.Sphere: {
                    var r = (double)volume.Radius;

                    if (r <= 0.0) { return false; }
                    unitVolume = (((4.0 / 3.0) * Math.PI) * ((r * r) * r));
                    var iso = ((0.4 * unitVolume) * (r * r));

                    ixx = iso;
                    iyy = iso;
                    izz = iso;
                    return true;
                }
            case FixedBodyColliderKind.Capsule: {
                    var r = (double)volume.Radius;

                    if (r <= 0.0) { return false; }

                    var ex = (double)volume.Endpoint.X;
                    var ey = (double)volume.Endpoint.Y;
                    var ez = (double)volume.Endpoint.Z;
                    var sx = (ex - centroidX);
                    var sy = (ey - centroidY);
                    var sz = (ez - centroidZ);

                    centroidX = (0.5 * (centroidX + ex));
                    centroidY = (0.5 * (centroidY + ey));
                    centroidZ = (0.5 * (centroidZ + ez));

                    var hSq = (((sx * sx) + (sy * sy)) + (sz * sz));
                    var h = Math.Sqrt(d: hSq);
                    var rSq = (r * r);
                    var vCyl = ((Math.PI * rSq) * h);
                    var vSph = (((4.0 / 3.0) * Math.PI) * (rSq * r));

                    unitVolume = (vCyl + vSph);
                    var iAxial = ((vCyl * (0.5 * rSq)) + (vSph * (0.4 * rSq)));
                    var iPerp = ((vCyl * ((0.25 * rSq) + (hSq / 12.0))) +
                                 (vSph * (((0.4 * rSq) + (0.25 * hSq)) + ((0.375 * r) * h))));

                    if (h <= 0.0) {
                        ixx = iAxial;
                        iyy = iAxial;
                        izz = iAxial;
                    }
                    else {
                        var ux = (sx / h);
                        var uy = (sy / h);
                        var uz = (sz / h);
                        var diff = (iAxial - iPerp);

                        ixx = (iPerp + (diff * (ux * ux)));
                        iyy = (iPerp + (diff * (uy * uy)));
                        izz = (iPerp + (diff * (uz * uz)));
                        ixy = (diff * (ux * uy));
                        ixz = (diff * (ux * uz));
                        iyz = (diff * (uy * uz));
                    }
                    return true;
                }
            case FixedBodyColliderKind.Box:
            case FixedBodyColliderKind.Ellipsoid: {
                    var rx = (double)volume.HalfExtents.X;
                    var ry = (double)volume.HalfExtents.Y;
                    var rz = (double)volume.HalfExtents.Z;

                    if ((rx <= 0.0) || (ry <= 0.0) || (rz <= 0.0)) { return false; }

                    double lx, ly, lz;

                    if (volume.Kind == FixedBodyColliderKind.Box) {
                        unitVolume = (((8.0 * rx) * ry) * rz);
                        lx = ((unitVolume * ((ry * ry) + (rz * rz))) / 3.0);
                        ly = ((unitVolume * ((rx * rx) + (rz * rz))) / 3.0);
                        lz = ((unitVolume * ((rx * rx) + (ry * ry))) / 3.0);
                    }
                    else {
                        unitVolume = (((4.0 / 3.0) * Math.PI) * ((rx * ry) * rz));
                        lx = ((unitVolume * ((ry * ry) + (rz * rz))) / 5.0);
                        ly = ((unitVolume * ((rx * rx) + (rz * rz))) / 5.0);
                        lz = ((unitVolume * ((rx * rx) + (ry * ry))) / 5.0);
                    }

                    RotateDiagonalTensor(
                        rotation: volume.Rotation,
                        lx: lx,
                        ly: ly,
                        lz: lz,
                        ixx: out ixx,
                        iyy: out iyy,
                        izz: out izz,
                        ixy: out ixy,
                        ixz: out ixz,
                        iyz: out iyz
                    );
                    return true;
                }
            case FixedBodyColliderKind.Polyhedron: {
                    var r = (double)volume.HalfExtents.X;

                    if (r <= 0.0) { return false; }
                    unitVolume = (FixedPolyhedra.VolumeCoefficient(solid: volume.Solid) * ((r * r) * r));
                    var iso = ((FixedPolyhedra.InertiaCoefficient(solid: volume.Solid) * unitVolume) * (r * r));

                    ixx = iso;
                    iyy = iso;
                    izz = iso;
                    return true;
                }
            default:
                return false;
        }
    }

    private static void RotateDiagonalTensor(
        FixedQuaternion rotation,
        double lx,
        double ly,
        double lz,
        out double ixx,
        out double iyy,
        out double izz,
        out double ixy,
        out double ixz,
        out double iyz
    ) {
        var qx = (double)rotation.X;
        var qy = (double)rotation.Y;
        var qz = (double)rotation.Z;
        var qw = (double)rotation.W;
        var norm = Math.Sqrt(d: ((((qx * qx) + (qy * qy)) + (qz * qz)) + (qw * qw)));

        if (norm > 0.0) {
            qx /= norm;
            qy /= norm;
            qz /= norm;
            qw /= norm;
        }

        var xx = (qx * qx);
        var yy = (qy * qy);
        var zz = (qz * qz);
        var xy = (qx * qy);
        var xz = (qx * qz);
        var yz = (qy * qz);
        var wx = (qw * qx);
        var wy = (qw * qy);
        var wz = (qw * qz);

        var r00 = (1.0 - (2.0 * (yy + zz)));
        var r10 = (2.0 * (xy + wz));
        var r20 = (2.0 * (xz - wy));

        var r01 = (2.0 * (xy - wz));
        var r11 = (1.0 - (2.0 * (xx + zz)));
        var r21 = (2.0 * (yz + wx));

        var r02 = (2.0 * (xz + wy));
        var r12 = (2.0 * (yz - wx));
        var r22 = (1.0 - (2.0 * (xx + yy)));

        ixx = (((lx * (r00 * r00)) + (ly * (r01 * r01))) + (lz * (r02 * r02)));
        iyy = (((lx * (r10 * r10)) + (ly * (r11 * r11))) + (lz * (r12 * r12)));
        izz = (((lx * (r20 * r20)) + (ly * (r21 * r21))) + (lz * (r22 * r22)));
        ixy = (((lx * (r00 * r10)) + (ly * (r01 * r11))) + (lz * (r02 * r12)));
        ixz = (((lx * (r00 * r20)) + (ly * (r01 * r21))) + (lz * (r02 * r22)));
        iyz = (((lx * (r10 * r20)) + (ly * (r11 * r21))) + (lz * (r12 * r22)));
    }

    private static double VolumeBoundingRadiusAboutCom(in FixedBodyColliderVolume volume, double comX, double comY, double comZ) {
        if (volume.Kind == FixedBodyColliderKind.Capsule) {
            var d1x = ((double)volume.Center.X - comX);
            var d1y = ((double)volume.Center.Y - comY);
            var d1z = ((double)volume.Center.Z - comZ);
            var d2x = ((double)volume.Endpoint.X - comX);
            var d2y = ((double)volume.Endpoint.Y - comY);
            var d2z = ((double)volume.Endpoint.Z - comZ);
            var d = Math.Max(
                val1: Math.Sqrt(d: (((d1x * d1x) + (d1y * d1y)) + (d1z * d1z))),
                val2: Math.Sqrt(d: (((d2x * d2x) + (d2y * d2y)) + (d2z * d2z)))
            );

            return (d + (double)volume.Radius);
        }

        var dx = ((double)volume.Center.X - comX);
        var dy = ((double)volume.Center.Y - comY);
        var dz = ((double)volume.Center.Z - comZ);
        var dist = Math.Sqrt(d: (((dx * dx) + (dy * dy)) + (dz * dz)));
        var hx = (double)volume.HalfExtents.X;
        var hy = (double)volume.HalfExtents.Y;
        var hz = (double)volume.HalfExtents.Z;
        var extent = volume.Kind switch {
            FixedBodyColliderKind.Sphere => (double)volume.Radius,
            FixedBodyColliderKind.Box => Math.Sqrt(d: (((hx * hx) + (hy * hy)) + (hz * hz))),
            FixedBodyColliderKind.Ellipsoid => Math.Max(val1: hx, val2: Math.Max(val1: hy, val2: hz)),
            FixedBodyColliderKind.Polyhedron => hx,
            _ => 0.0,
        };

        return (dist + extent);
    }

    // On a principal axis an ellipsoid's support point lies on that axis. This also admits rotations
    // inside an equal-radius plane and permutations of the principal axes; the resulting body-axis
    // radii, rather than the primitive's original ordering, determine its diagonal inertia. The
    // tolerance covers two fixed-point rotations and support normalization, not physical tilt.
    private static bool TryPrincipalEllipsoidRadii(FixedBodyColliderVolume volume, out FixedVector3 radii) {
        var x = (FixedRigidWitness.LocalSupportPoint(volume, FixedVector3.UnitX) - volume.Center);
        var y = (FixedRigidWitness.LocalSupportPoint(volume, FixedVector3.UnitY) - volume.Center);
        var z = (FixedRigidWitness.LocalSupportPoint(volume, FixedVector3.UnitZ) - volume.Center);
        var tolerance = (FixedQ4816.Epsilon * FixedQ4816.FromInteger(value: 2));

        radii = new FixedVector3(X: FixedQ4816.Abs(value: x.X), Y: FixedQ4816.Abs(value: y.Y), Z: FixedQ4816.Abs(value: z.Z));
        return ((FixedQ4816.Abs(value: x.Y) <= tolerance) && (FixedQ4816.Abs(value: x.Z) <= tolerance) &&
            (FixedQ4816.Abs(value: y.X) <= tolerance) && (FixedQ4816.Abs(value: y.Z) <= tolerance) &&
            (FixedQ4816.Abs(value: z.X) <= tolerance) && (FixedQ4816.Abs(value: z.Y) <= tolerance));
    }
}
