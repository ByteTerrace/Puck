using System.Numerics;

namespace Puck.Maths;

/// <summary>
/// The float helpers presentation code shares: admission checks on <see cref="System.Numerics"/> vectors, angle
/// wraps and easings over any IEEE 754 type, the −Z-forward attitude readbacks, and the unorm packers the GPU decodes.
/// Everything here is presentation-only floating point, outside the determinism contract: nothing it returns flows
/// back into simulation state, and a document or engine boundary that admits an authored float quantizes it to fixed
/// point through <see cref="FixedQ4816.FromDouble"/> or a vector door afterwards.
/// </summary>
public static class VectorFunctions {
    /// <summary>Packs two values as IEEE binary16, low lane first, using the runtime's nearest-even conversion.</summary>
    /// <param name="low">The low half, including its sign and any non-finite representation.</param>
    /// <param name="high">The high half.</param>
    /// <returns>The low binary16 bits followed by the high bits.</returns>
    public static uint PackHalf2x16(float low, float high) =>
        ((uint)BitConverter.HalfToUInt16Bits(value: ((Half)low))) | (((uint)BitConverter.HalfToUInt16Bits(value: ((Half)high))) << 16);

    /// <summary>Unpacks two IEEE binary16 values into single-precision lanes, low half first.</summary>
    /// <param name="packed">The two binary16 bit patterns.</param>
    /// <returns>The low value in X and the high value in Y.</returns>
    public static Vector2 UnpackHalf2x16(uint packed) => new(
        (float)BitConverter.UInt16BitsToHalf((ushort)packed), (float)BitConverter.UInt16BitsToHalf((ushort)(packed >> 16)));

    private const float UnormByteScale = 255f;
    private const float UnormShortScale = 65535f;

    /// <summary>Returns whether every component of <paramref name="vector"/> is finite (neither NaN nor an
    /// infinity).</summary>
    /// <param name="vector">The vector to test.</param>
    /// <returns><see langword="true"/> when every component is finite.</returns>
    public static bool IsFinite(Vector2 vector) => Vector2.AllWhereAllBitsSet(vector: Vector2.IsFinite(vector: vector));
    /// <summary>Returns whether every component of <paramref name="vector"/> is finite (neither NaN nor an
    /// infinity).</summary>
    /// <param name="vector">The vector to test.</param>
    /// <returns><see langword="true"/> when every component is finite.</returns>
    public static bool IsFinite(Vector3 vector) => Vector3.AllWhereAllBitsSet(vector: Vector3.IsFinite(vector: vector));
    /// <summary>Returns whether every component of <paramref name="vector"/> is finite (neither NaN nor an
    /// infinity).</summary>
    /// <param name="vector">The vector to test.</param>
    /// <returns><see langword="true"/> when every component is finite.</returns>
    public static bool IsFinite(Vector4 vector) => Vector4.AllWhereAllBitsSet(vector: Vector4.IsFinite(vector: vector));
    /// <summary>Returns whether every component of <paramref name="rotation"/> is finite (neither NaN nor an
    /// infinity).</summary>
    /// <param name="rotation">The rotation to test.</param>
    /// <returns><see langword="true"/> when every component is finite.</returns>
    public static bool IsFinite(Quaternion rotation) => IsFinite(vector: new Vector4(
        w: rotation.W,
        x: rotation.X,
        y: rotation.Y,
        z: rotation.Z
    ));
    /// <summary>Returns the largest component of <paramref name="value"/>: a box's longest side from its extent, or a
    /// lattice's coarsest spacing from its cell. The float twin of <see cref="FixedVector3.MaxComponent"/>.</summary>
    /// <param name="value">The vector.</param>
    /// <returns><c>Max(X, Max(Y, Z))</c> by <see cref="MathF.Max(float, float)"/>, which answers NaN when any component
    /// is NaN.</returns>
    public static float MaxComponent(Vector3 value) => MathF.Max(x: value.X, y: MathF.Max(x: value.Y, y: value.Z));
    /// <summary>Returns the smallest component of <paramref name="value"/>: a lattice's finest spacing from its cell, or
    /// a box's shortest side from its extent.</summary>
    /// <param name="value">The vector.</param>
    /// <returns><c>Min(X, Min(Y, Z))</c> by <see cref="MathF.Min(float, float)"/>, which answers NaN when any component
    /// is NaN.</returns>
    public static float MinComponent(Vector3 value) => MathF.Min(x: value.X, y: MathF.Min(x: value.Y, y: value.Z));

    /// <summary>Returns the first axis with the given component value, when the value is a component of the vector.</summary>
    public static int ComponentAxis(Vector3 value, float component) => value.X == component ? 0 : value.Y == component ? 1 : 2;
    /// <summary>Reduces an angle onto <c>(−π, π]</c>.</summary>
    /// <typeparam name="T">The IEEE 754 floating-point type.</typeparam>
    /// <param name="radians">The angle in radians.</param>
    /// <returns>The IEEE remainder of <paramref name="radians"/> by <c>2π</c>, with an exact <c>−π</c> mapped to
    /// <c>+π</c>; a non-finite angle passes through as the remainder leaves it.</returns>
    public static T WrapAngle<T>(T radians) where T : IFloatingPointIeee754<T> {
        var wrapped = T.Ieee754Remainder(
            left: radians,
            right: T.Tau
        );

        return ((wrapped == -T.Pi)
            ? T.Pi
            : wrapped
        );
    }
    /// <summary>Reduces an angle onto <c>[0, 2π)</c>.</summary>
    /// <typeparam name="T">The IEEE 754 floating-point type.</typeparam>
    /// <param name="radians">The angle in radians.</param>
    /// <returns>The IEEE remainder of <paramref name="radians"/> by <c>2π</c>, lifted by <c>2π</c> when negative; a
    /// lift that rounds to exactly <c>2π</c> answers zero, so the result is strictly below <c>2π</c>.</returns>
    public static T WrapTurn<T>(T radians) where T : IFloatingPointIeee754<T> {
        var wrapped = T.Ieee754Remainder(
            left: radians,
            right: T.Tau
        );

        if (T.IsNegative(value: wrapped)) {
            wrapped += T.Tau;
        }

        return ((wrapped >= T.Tau)
            ? T.Zero
            : wrapped
        );
    }
    /// <summary>Evaluates the Hermite smoothstep <c>t²(3 − 2t)</c> on an already-clamped progress fraction.</summary>
    /// <typeparam name="T">The IEEE 754 floating-point type.</typeparam>
    /// <param name="t">The progress fraction, in <c>[0, 1]</c>.</param>
    /// <returns><c>(t · t) · (3 − 2 · t)</c>, formed in that order, so the single and double instantiations keep the
    /// bits of the expression each render clock and key resolver evaluates.</returns>
    public static T Smoothstep<T>(T t) where T : IFloatingPointIeee754<T> =>
        ((t * t) * (T.CreateTruncating(value: 3) - (T.CreateTruncating(value: 2) * t)));
    /// <summary>Evaluates the Hermite smoothstep of <paramref name="x"/> between two edges.</summary>
    /// <typeparam name="T">The IEEE 754 floating-point type.</typeparam>
    /// <param name="edge0">The edge where the result is zero.</param>
    /// <param name="edge1">The edge where the result is one.</param>
    /// <param name="x">The value to map.</param>
    /// <returns><see cref="Smoothstep{T}(T)"/> of <c>(x − edge0) / (edge1 − edge0)</c> clamped to <c>[0, 1]</c>;
    /// equal edges make the step <c>x &lt; edge0 ? 0 : 1</c>.</returns>
    public static T Smoothstep<T>(T edge0, T edge1, T x) where T : IFloatingPointIeee754<T> {
        if (edge0 == edge1) {
            return ((x < edge0)
                ? T.Zero
                : T.One
            );
        }

        return Smoothstep(t: T.Clamp(
            max: T.One,
            min: T.Zero,
            value: ((x - edge0) / (edge1 - edge0))
        ));
    }
    /// <summary>Returns the fractional part of a value, <c>x − ⌊x⌋</c>.</summary>
    /// <typeparam name="T">The IEEE 754 floating-point type.</typeparam>
    /// <param name="x">The value.</param>
    /// <returns>A value in <c>[0, 1)</c> for a finite <paramref name="x"/>, the same for both signs of a value with
    /// the same fraction below its floor.</returns>
    public static T Fract<T>(T x) where T : IFloatingPointIeee754<T> =>
        (x - T.Floor(x: x));
    /// <summary>Creates the shortest-arc rotation taking the direction of <paramref name="from"/> to the direction of
    /// <paramref name="to"/>.</summary>
    /// <param name="from">The start direction, of any non-zero length.</param>
    /// <param name="to">The end direction, of any non-zero length.</param>
    /// <returns>The unit rotation with <c>Transform(from, rotation)</c> along <paramref name="to"/>:
    /// <see cref="Quaternion.Identity"/> when either input is zero or not finite or the two already align, and a half
    /// turn about <see cref="Perpendicular"/> of the normalized <paramref name="from"/> when their cosine is within
    /// <c>1e-6</c> of <c>−1</c>, where no cross product names an axis; inside that band the half turn carries the
    /// start to within the band's angle of the end.</returns>
    public static Quaternion ShortestArc(Vector3 from, Vector3 to) {
        // Within this of antiparallel the rotor's scalar 1 + cosine is noise against the cross product's rounding,
        // so the half turn about a named perpendicular takes over; it carries the start to within the same gap of
        // the end. A nearly aligned pair needs no such guard: its rotor (cross, 1 + cosine) normalizes stably.
        const float AntiparallelTolerance = 1e-6f;

        var fromLengthSquared = from.LengthSquared();
        var toLengthSquared = to.LengthSquared();

        if (
            !float.IsFinite(f: fromLengthSquared) ||
            !float.IsFinite(f: toLengthSquared) ||
            (fromLengthSquared == 0f) ||
            (toLengthSquared == 0f)
        ) {
            return Quaternion.Identity;
        }

        var start = (from / MathF.Sqrt(x: fromLengthSquared));
        var end = (to / MathF.Sqrt(x: toLengthSquared));
        var cosine = Vector3.Dot(
            vector1: start,
            vector2: end
        );
        var axis = Vector3.Cross(
            vector1: start,
            vector2: end
        );

        // The cross product resolves a small angle the cosine has already rounded to one: only a vanished cross
        // product with a positive cosine is alignment.
        if (
            (axis == Vector3.Zero) &&
            (cosine > 0f)
        ) {
            return Quaternion.Identity;
        }
        if (cosine <= (-1f + AntiparallelTolerance)) {
            return Quaternion.CreateFromAxisAngle(
                angle: MathF.PI,
                axis: Perpendicular(direction: start)
            );
        }

        return Quaternion.Normalize(value: new Quaternion(
            w: (1f + cosine),
            x: axis.X,
            y: axis.Y,
            z: axis.Z
        ));
    }
    /// <summary>Returns the angle a rotation turns through, whichever of its two signs it is written with.</summary>
    /// <param name="turn">The rotation, unit or nearly so.</param>
    /// <returns>The angle in radians, in <c>[0, π]</c>: <c>2·atan2(|v|, |w|)</c> of the vector part <c>v</c> and the
    /// scalar part <c>w</c>, which stays accurate near zero and near a half turn where an arc cosine of <c>|w|</c>
    /// does not.</returns>
    public static float TurnAngle(Quaternion turn) => (2f * MathF.Atan2(
        x: MathF.Abs(x: turn.W),
        y: new Vector3(x: turn.X, y: turn.Y, z: turn.Z).Length()
    ));
    /// <summary>Returns the sign of a rotation whose scalar part is not negative: the same rotation, written so that two
    /// spellings of one turn under a half turn store one value.</summary>
    /// <param name="turn">The rotation.</param>
    /// <returns><paramref name="turn"/>, negated when its scalar part is negative.</returns>
    public static Quaternion WithPositiveScalar(Quaternion turn) => ((turn.W < 0f) ? Quaternion.Negate(value: turn) : turn);
    /// <summary>Interpolates along the great arc from one rotation to another as they are written, without choosing
    /// the shorter of the two arcs by sign as <see cref="Quaternion.Slerp"/> does. Between two rotations whose scalar
    /// parts are both positive (<see cref="WithPositiveScalar"/>) this is the arc on the rest side: its scalar part is a
    /// sum of the two ends' scalar parts with non-negative weights adding to at least one, so the angle along it never
    /// exceeds the larger end's, and a quarter turn to the opposite quarter turn passes through rest.</summary>
    /// <param name="from">The rotation at <paramref name="amount"/> zero, unit.</param>
    /// <param name="to">The rotation at <paramref name="amount"/> one, unit, in the same hemisphere's sign convention
    /// as <paramref name="from"/>; it is not negated.</param>
    /// <param name="amount">The fraction of the arc, in <c>[0, 1]</c>.</param>
    /// <returns>The unit rotation at <paramref name="amount"/> along the arc; <paramref name="from"/> at zero and
    /// <paramref name="to"/> at one.</returns>
    public static Quaternion Arc(Quaternion from, Quaternion to, float amount) {
        // Below this arc the sine ratio loses precision, and a normalized straight line is the arc to within float
        // rounding.
        const float SmallArc = 1e-4f;

        if (amount <= 0f) { return from; }
        if (amount >= 1f) { return to; }

        var sum = (from + to);
        var difference = (to - from);
        // The angle between the two as 4-vectors, from the half-chord and the half-sum, which neither an arc cosine
        // near one nor one near minus one would give accurately.
        var angle = (2f * MathF.Atan2(x: sum.Length(), y: difference.Length()));

        if (angle < SmallArc) { return Quaternion.Normalize(value: Quaternion.Lerp(quaternion1: from, quaternion2: to, amount: amount)); }

        var sine = MathF.Sin(x: angle);
        var first = (MathF.Sin(x: ((1f - amount) * angle)) / sine);
        var second = (MathF.Sin(x: (amount * angle)) / sine);

        return Quaternion.Normalize(value: ((from * first) + (to * second)));
    }
    /// <summary>Scales a rotation's angle about its own axis: the fraction of the turn a weight of that fraction
    /// gives.</summary>
    /// <param name="turn">The rotation, unit.</param>
    /// <param name="fraction">The fraction of its angle, in <c>[0, 1]</c> for a weight.</param>
    /// <returns>The rotation about <paramref name="turn"/>'s axis by <paramref name="fraction"/> of its angle, measured
    /// on the sign whose scalar part is not negative, so the result is at most a half turn;
    /// <see cref="Quaternion.Identity"/> for a zero fraction or an identity turn, and <paramref name="turn"/> itself at
    /// one.</returns>
    public static Quaternion ScaleTurn(Quaternion turn, float fraction) {
        if (fraction == 1f) { return turn; }

        var positive = WithPositiveScalar(turn: turn);
        var axis = new Vector3(x: positive.X, y: positive.Y, z: positive.Z);
        var length = axis.Length();

        if ((fraction == 0f) || (length == 0f)) { return Quaternion.Identity; }

        var half = ((0.5f * fraction) * TurnAngle(turn: positive));
        var (sine, cosine) = MathF.SinCos(x: half);

        return new Quaternion(vectorPart: (axis * (sine / length)), scalarPart: cosine);
    }
    /// <summary>Turns one direction toward another about the shortest arc between them: the spherical blend of two
    /// directions, whose angle changes evenly with the amount where a straight blend's would bunch toward the middle.</summary>
    /// <param name="from">The direction at <paramref name="amount"/> zero, of any non-zero length.</param>
    /// <param name="to">The direction at <paramref name="amount"/> one, of any non-zero length.</param>
    /// <param name="amount">The fraction of the turn, in <c>[0, 1]</c>.</param>
    /// <returns>The unit direction <paramref name="amount"/> of the way from <paramref name="from"/> to
    /// <paramref name="to"/> (<see cref="ShortestArc"/> scaled by <see cref="ScaleTurn"/>); the normalized
    /// <paramref name="from"/> when the two align or either has no direction, and <see cref="Vector3.UnitY"/> when
    /// <paramref name="from"/> has none.</returns>
    public static Vector3 TurnToward(Vector3 from, Vector3 to, float amount) => NormalizeOr(
        fallback: Vector3.UnitY,
        value: Vector3.Transform(rotation: ScaleTurn(fraction: amount, turn: ShortestArc(from: from, to: to)), value: from)
    );
    /// <summary>Creates the rotation that carries the local axes onto an orthonormal right, up and forward basis: local
    /// +X onto <paramref name="right"/>, +Y onto <paramref name="up"/> and +Z onto <paramref name="forward"/>, under
    /// <see cref="System.Numerics"/>' row-vector <see cref="Vector3.Transform(Vector3, Quaternion)"/>.</summary>
    /// <param name="right">The unit image of local +X.</param>
    /// <param name="up">The unit image of local +Y, orthogonal to <paramref name="right"/>.</param>
    /// <param name="forward">The unit image of local +Z, orthogonal to both; <c>right × up</c> for a proper rotation.</param>
    /// <returns><see cref="Quaternion.CreateFromRotationMatrix"/> of the matrix whose rows are the basis.</returns>
    public static Quaternion FromBasis(Vector3 right, Vector3 up, Vector3 forward) => Quaternion.CreateFromRotationMatrix(matrix: new Matrix4x4(
        m11: right.X, m12: right.Y, m13: right.Z, m14: 0f,
        m21: up.X, m22: up.Y, m23: up.Z, m24: 0f,
        m31: forward.X, m32: forward.Y, m33: forward.Z, m34: 0f,
        m41: 0f, m42: 0f, m43: 0f, m44: 1f
    ));
    /// <summary>Returns the world-axis half-extent of a box whose own axes point along three world directions: on each
    /// world axis, <c>|axisX|·h.X + |axisY|·h.Y + |axisZ|·h.Z</c> of that axis's components, summed in that order. The
    /// float twin of <see cref="FixedAabb.OrientedHalfExtent(FixedVector3, FixedVector3, FixedVector3, FixedVector3)"/>.</summary>
    /// <param name="axisX">The world image of the box's local +X axis; its length scales the extent.</param>
    /// <param name="axisY">The world image of the box's local +Y axis.</param>
    /// <param name="axisZ">The world image of the box's local +Z axis.</param>
    /// <param name="halfExtent">The half-extent along the box's own axes.</param>
    /// <returns>The world-axis half-extent.</returns>
    public static Vector3 OrientedHalfExtent(Vector3 axisX, Vector3 axisY, Vector3 axisZ, Vector3 halfExtent) =>
        (((Vector3.Abs(value: axisX) * halfExtent.X) + (Vector3.Abs(value: axisY) * halfExtent.Y)) + (Vector3.Abs(value: axisZ) * halfExtent.Z));
    /// <summary>Returns the world-axis half-extent of a box carried through a matrix's linear part.</summary>
    /// <param name="matrix">The box-to-world matrix; its rows <c>M1*</c>, <c>M2*</c> and <c>M3*</c> are the images of
    /// local +X, +Y and +Z under the row-vector convention, scale included.</param>
    /// <param name="halfExtent">The half-extent along the box's own axes.</param>
    /// <returns><see cref="OrientedHalfExtent(Vector3, Vector3, Vector3, Vector3)"/> of the matrix's three rows.</returns>
    public static Vector3 OrientedHalfExtent(in Matrix4x4 matrix, Vector3 halfExtent) => OrientedHalfExtent(
        axisX: new Vector3(x: matrix.M11, y: matrix.M12, z: matrix.M13),
        axisY: new Vector3(x: matrix.M21, y: matrix.M22, z: matrix.M23),
        axisZ: new Vector3(x: matrix.M31, y: matrix.M32, z: matrix.M33),
        halfExtent: halfExtent
    );
    /// <summary>Returns a vector scaled to unit length, or a fallback where it is too short or not finite to have a
    /// direction.</summary>
    /// <param name="value">The vector.</param>
    /// <param name="fallback">The vector returned where <paramref name="value"/> has no direction.</param>
    /// <param name="shortest">The shortest length that still has a direction; at least zero, and a zero-length vector
    /// never has one.</param>
    /// <returns><paramref name="value"/> over its length, or <paramref name="fallback"/>.</returns>
    public static Vector3 NormalizeOr(Vector3 value, Vector3 fallback, float shortest = 0f) {
        var length = value.Length();

        return (((length > shortest) && float.IsFinite(f: length)) ? (value / length) : fallback);
    }
    /// <summary>Returns the smallest sphere containing two spheres: the one that contains the other, or the sphere spanning
    /// both along the line through their centres.</summary>
    /// <param name="centerA">The first sphere's centre.</param>
    /// <param name="radiusA">The first sphere's radius; zero or more.</param>
    /// <param name="centerB">The second sphere's centre.</param>
    /// <param name="radiusB">The second sphere's radius; zero or more.</param>
    /// <returns>The enclosing sphere's centre and radius.</returns>
    public static (Vector3 Center, float Radius) EncloseSpheres(Vector3 centerA, float radiusA, Vector3 centerB, float radiusB) {
        var distance = Vector3.Distance(value1: centerA, value2: centerB);

        if ((distance + radiusB) <= radiusA) {
            return (centerA, radiusA);
        }
        if ((distance + radiusA) <= radiusB) {
            return (centerB, radiusB);
        }

        var radius = (0.5f * ((distance + radiusA) + radiusB));

        return ((centerA + (Vector3.Normalize(value: (centerB - centerA)) * (radius - radiusA))), radius);
    }
    /// <summary>Returns the dot product of two vectors in double precision, each component product taken in doubles
    /// before the sum, so a plane test on float coordinates loses nothing to the products' rounding.</summary>
    /// <param name="first">The first vector.</param>
    /// <param name="second">The second vector.</param>
    /// <returns>The dot product.</returns>
    public static double DotWide(Vector3 first, Vector3 second) => (((((double)first.X) * second.X) + (((double)first.Y) * second.Y)) + (((double)first.Z) * second.Z));
    /// <summary>Returns a unit vector perpendicular to a direction.</summary>
    /// <param name="direction">The direction, of any non-zero length.</param>
    /// <returns>The normalized cross product of <paramref name="direction"/> with the basis axis it is least aligned
    /// with — the axis whose component has the smallest magnitude — so the cross product never collapses;
    /// <see cref="Vector3.UnitY"/> for a zero or non-finite direction, which has no perpendicular.</returns>
    public static Vector3 Perpendicular(Vector3 direction) {
        if (
            !IsFinite(vector: direction) ||
            (direction == Vector3.Zero)
        ) {
            return Vector3.UnitY;
        }

        var absolute = Vector3.Abs(value: direction);
        var axis = (((absolute.X <= absolute.Y) && (absolute.X <= absolute.Z))
            ? Vector3.UnitX
            : ((absolute.Y <= absolute.Z)
                ? Vector3.UnitY
                : Vector3.UnitZ)
        );

        return Vector3.Normalize(value: Vector3.Cross(
            vector1: direction,
            vector2: axis
        ));
    }
    /// <summary>Returns the yaw of an attitude's forward under the engine's −Z-forward convention: zero facing −Z, a
    /// positive yaw turning left about +Y.</summary>
    /// <param name="attitude">The attitude.</param>
    /// <returns><see cref="YawOf(Vector3)"/> of <c>Transform(−UnitZ, attitude)</c>, in <c>(−π, π]</c>.</returns>
    public static float YawOf(Quaternion attitude) =>
        YawOf(facing: Vector3.Transform(
            rotation: attitude,
            value: -Vector3.UnitZ
        ));
    /// <summary>Returns the yaw of a facing under the engine's −Z-forward convention.</summary>
    /// <param name="facing">The facing, of any non-zero length.</param>
    /// <returns><c>Atan2(−facing.X, −facing.Z)</c>, in <c>(−π, π]</c>; zero for a facing with no planar part, and
    /// <c>+π</c> for one facing +Z (the negations are subtractions from zero, so a zero X never reads as the
    /// negative zero that would put +Z at <c>−π</c>).</returns>
    public static float YawOf(Vector3 facing) =>
        MathF.Atan2(
            x: (0f - facing.Z),
            y: (0f - facing.X)
        );
    /// <summary>Returns the pitch of a facing: its elevation above the XZ plane, positive looking up.</summary>
    /// <param name="facing">The facing, of any non-zero length.</param>
    /// <returns><c>Atan2(facing.Y, √(facing.X² + facing.Z²))</c>, in <c>[−π/2, π/2]</c>.</returns>
    public static float PitchOf(Vector3 facing) =>
        MathF.Atan2(
            x: MathF.Sqrt(x: ((facing.X * facing.X) + (facing.Z * facing.Z))),
            y: facing.Y
        );
    /// <summary>Decomposes an attitude into the yaw, pitch and roll that <c>Ry(yaw)·Rx(pitch)·Rz(roll)</c> rebuilds
    /// it from, under the −Z-forward convention.</summary>
    /// <param name="attitude">The attitude.</param>
    /// <returns>The yaw of the rotated −Z (<see cref="YawOf(Quaternion)"/>), the pitch as the arcsine of the rotated
    /// forward's Y, and the roll as <c>Atan2(right.Y, up.Y)</c> over the rotated +X and +Y; all in radians.</returns>
    public static (float Yaw, float Pitch, float Roll) EulerOf(Quaternion attitude) {
        var forward = Vector3.Transform(
            rotation: attitude,
            value: -Vector3.UnitZ
        );
        var up = Vector3.Transform(
            rotation: attitude,
            value: Vector3.UnitY
        );
        var right = Vector3.Transform(
            rotation: attitude,
            value: Vector3.UnitX
        );

        return (
            YawOf(facing: forward),
            MathF.Asin(x: Math.Clamp(
                max: 1f,
                min: -1f,
                value: forward.Y
            )),
            MathF.Atan2(
                x: up.Y,
                y: right.Y
            )
        );
    }
    /// <summary>Returns the unit facing of a yaw and a pitch under the −Z-forward convention.</summary>
    /// <param name="yaw">The yaw in radians; zero faces −Z and a positive yaw turns left about +Y.</param>
    /// <param name="pitch">The pitch in radians, positive looking up.</param>
    /// <returns><c>(−sin yaw · cos pitch, sin pitch, −cos yaw · cos pitch)</c>, the inverse of
    /// <see cref="YawOf(Vector3)"/> and <see cref="PitchOf"/> up to rounding.</returns>
    public static Vector3 Heading(float yaw, float pitch) => new(
        x: (-MathF.Sin(x: yaw) * MathF.Cos(x: pitch)),
        y: MathF.Sin(x: pitch),
        z: (-MathF.Cos(x: yaw) * MathF.Cos(x: pitch))
    );
    /// <summary>Quantizes a unit-range value to an unsigned 8-bit normalized code.</summary>
    /// <param name="value">The value, clamped to <c>[0, 1]</c>; not-a-number codes as zero.</param>
    /// <returns><c>round(clamp(value) · 255)</c>, to nearest with ties to even, with the product formed in double
    /// where it is exact for every single-precision input, so the rounding is of the true product rather than of
    /// its single-precision rounding.</returns>
    public static byte ToUnorm8(float value) =>
        ToUnorm8(value: ((double)value));
    /// <summary>Quantizes a unit-range value to an unsigned 8-bit normalized code.</summary>
    /// <param name="value">The value, clamped to <c>[0, 1]</c>; not-a-number codes as zero.</param>
    /// <returns><c>round(clamp(value) · 255)</c>, to nearest with ties to even, the product formed in double: a
    /// product that itself rounds to a half in binary64 therefore takes the even code.</returns>
    public static byte ToUnorm8(double value) =>
        (double.IsNaN(d: value)
            ? ((byte)0)
            : ((byte)Math.Round(
                mode: MidpointRounding.ToEven,
                value: (Math.Clamp(
                    max: 1.0,
                    min: 0.0,
                    value: value
                ) * 255.0)
            )));
    /// <summary>Packs a colour into the <c>R8G8B8A8_UNORM</c> word a shader reads back as <c>rgba</c>: red in the
    /// low byte, alpha in the high.</summary>
    /// <param name="rgba">The colour, each lane clamped to <c>[0, 1]</c>.</param>
    /// <returns><c>r | g &lt;&lt; 8 | b &lt;&lt; 16 | a &lt;&lt; 24</c>, each lane <see cref="ToUnorm8(float)"/>.</returns>
    public static uint PackRgba8(Vector4 rgba) =>
        ((uint)ToUnorm8(value: rgba.X)) |
         (((uint)ToUnorm8(value: rgba.Y)) << 8) |
         (((uint)ToUnorm8(value: rgba.Z)) << 16) |
         (((uint)ToUnorm8(value: rgba.W)) << 24);
    /// <summary>Packs a texture coordinate into the unorm2x16 word <c>sdfGlyphUnpackUv</c> decodes: <c>u</c> in the
    /// low half, <c>v</c> in the high, each <c>round(clamp(x) · 65535)</c>.</summary>
    /// <param name="uv">The coordinate, each lane clamped to <c>[0, 1]</c>; not-a-number codes as zero.</param>
    /// <returns><c>u | v &lt;&lt; 16</c>, each lane rounded to nearest with ties to even.</returns>
    public static uint PackUnorm2x16(Vector2 uv) =>
        ToUnorm16(value: uv.X) | (ToUnorm16(value: uv.Y) << 16);
    /// <summary>Unpacks an <c>R8G8B8A8_UNORM</c> word into its four unit-range lanes.</summary>
    /// <param name="packed">The word, red in the low byte and alpha in the high.</param>
    /// <returns>Each byte divided by <c>255</c>, as <c>(r, g, b, a)</c>.</returns>
    public static Vector4 UnpackRgba8(uint packed) => new(
        w: (((packed >> 24) & 0xFFU) / UnormByteScale),
        x: ((packed & 0xFFU) / UnormByteScale),
        y: (((packed >> 8) & 0xFFU) / UnormByteScale),
        z: (((packed >> 16) & 0xFFU) / UnormByteScale)
    );

    // The product is formed in double, where it is exact for every single-precision input.
    private static uint ToUnorm16(float value) =>
        (float.IsNaN(f: value)
            ? 0U
            : ((uint)Math.Round(
                mode: MidpointRounding.ToEven,
                value: (((double)Math.Clamp(
                    max: 1f,
                    min: 0f,
                    value: value
                )) * UnormShortScale)
            )));
    /// <summary>Returns the squared Euclidean distance between two equal-length points, summed in <see cref="Vector{T}"/>
    /// lanes and then the scalar tail. Each coordinate's difference is squared directly rather than expanded through
    /// norms, so nearly equal points far from the origin lose no precision to cancellation. The lane width makes the
    /// summation order, and so the last bits, depend on the machine.</summary>
    /// <param name="left">The first point.</param>
    /// <param name="right">The second point; must be as long as <paramref name="left"/>.</param>
    /// <returns>The sum of squared coordinate differences.</returns>
    /// <exception cref="ArgumentException"><paramref name="right"/> differs in length from <paramref name="left"/>.</exception>
    public static double SquaredDistance(ReadOnlySpan<double> left, ReadOnlySpan<double> right) {
        if (left.Length != right.Length) {
            throw new ArgumentException(message: "The points must have the same length.", paramName: nameof(right));
        }

        var width = Vector<double>.Count;
        var sum = Vector<double>.Zero;
        var i = 0;

        for (; (i <= (left.Length - width)); i += width) {
            var delta = (new Vector<double>(values: left[i..]) - new Vector<double>(values: right[i..]));

            sum += (delta * delta);
        }

        var distance = Vector.Sum(value: sum);

        for (; (i < left.Length); i++) {
            var delta = (left[i] - right[i]);

            distance += (delta * delta);
        }

        return distance;
    }
}
