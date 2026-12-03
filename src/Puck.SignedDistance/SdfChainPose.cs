using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>The forward map a chain's Translate, Rotate and Scale point operations invert:
/// <c>world = Position + Rotation·(Scale ⊙ local)</c>, with <see cref="Scale"/> a signed per-axis factor. The generic walk
/// maps a point through each <see cref="SdfOp.Translate"/> (<c>p - t</c>), <see cref="SdfOp.Rotate"/> (inverse rotation)
/// and <see cref="SdfOp.Scale"/> (<c>p / s</c> per axis, every later candidate times the instruction's distance factor)
/// in turn; composing them here gives the same local point as <c>(Rotation⁻¹·(world - Position)) / Scale</c>. A rotation
/// after a mirror is carried as its conjugate by the mirror, a rotation again, so the mirror stays the last factor; a
/// rotation after a stretch (an unequal axis magnitude) has no such form and does not compose. The skip spheres carry a
/// shape's bound forward through the pose while it is a similarity, and the rigid plan packs its inverse as a leaf's
/// pose, so the two read one composition.</summary>
internal struct SdfChainPose {
    /// <summary>Gets the identity pose.</summary>
    public static SdfChainPose Identity => new() { Rotation = Quaternion.Identity, Scale = Vector3.One };

    /// <summary>The local frame's origin in the chain frame.</summary>
    public Vector3 Position;
    /// <summary>The local frame's orientation in the chain frame.</summary>
    public Quaternion Rotation;
    /// <summary>The accumulated per-axis scale: a negative axis mirrors it. Exactly one on every axis until a Scale
    /// instruction other than the identity.</summary>
    public Vector3 Scale;
    /// <summary>Whether a Scale instruction that is not a similarity (<see cref="IsSimilarityScale"/>) has composed: the
    /// candidate then underestimates by its least axis, no sphere bounds it, and no rotation composes after it.</summary>
    public bool Stretched;

    /// <summary>Gets whether the pose moves no point: no offset, rotation or scale.</summary>
    public readonly bool IsIdentity => ((Position == Vector3.Zero) && Rotation.IsIdentity && (Scale == Vector3.One));
    /// <summary>Gets whether every Scale composed so far was a similarity, so the pose is a rotation, a uniform scale and
    /// at most a mirror, and every candidate is <see cref="Magnitude"/> times the local field.</summary>
    public readonly bool IsSimilarity => !Stretched;
    /// <summary>Gets whether the pose's scale is one positive value on every axis: no mirror and no stretch.</summary>
    public readonly bool IsUniform => ((Scale.X > 0f) && (Scale.X == Scale.Y) && (Scale.Y == Scale.Z));
    /// <summary>Gets the similarity's scale magnitude, the factor every candidate carries; meaningful while
    /// <see cref="IsSimilarity"/>.</summary>
    public readonly float Magnitude => MathF.Abs(x: Scale.X);

    /// <summary>Returns whether a <see cref="SdfOp.Scale"/> instruction's data is a similarity: its three axes one
    /// magnitude, which is also its distance factor, so it divides the point and multiplies the distance by that value up
    /// to a mirror. A uniform scale and <see cref="SdfProgramBuilder.MirrorX"/> are; a stretch is not.</summary>
    /// <param name="data0">The instruction's first data vector.</param>
    /// <returns>Whether the scale is a similarity.</returns>
    public static bool IsSimilarityScale(Vector4 data0) {
        var magnitude = MathF.Abs(x: data0.X);

        return ((magnitude > 0f) && (MathF.Abs(x: data0.Y) == magnitude) && (MathF.Abs(x: data0.Z) == magnitude) && (data0.W == magnitude));
    }

    /// <summary>Composes a <see cref="SdfOp.Translate"/>: its offset is authored in the scaled local frame, so it reaches
    /// the chain frame through <see cref="Scale"/> (exact when the scale is one).</summary>
    /// <param name="data0">The instruction's first data vector.</param>
    public void Translate(Vector4 data0) =>
        Position += Vector3.Transform(
            rotation: Rotation,
            value: (new Vector3(x: data0.X, y: data0.Y, z: data0.Z) * Scale)
        );
    /// <summary>Composes a <see cref="SdfOp.Rotate"/> while the pose is a similarity. A uniform scale commutes with it;
    /// a mirror <c>D</c> turns it into <c>D·R·D</c>, the rotation whose quaternion keeps <c>w</c> and multiplies the
    /// vector part by <c>det(D)·sign(Scale)</c>, so the scale stays the pose's last factor.</summary>
    /// <param name="data0">The instruction's first data vector, the quaternion.</param>
    /// <returns>Whether the rotation composed; a stretched pose is unchanged.</returns>
    public bool TryRotate(Vector4 data0) {
        if (Stretched) { return false; }

        var sign = Vector3.CopySign(value: Vector3.One, sign: Scale);
        var axis = (new Vector3(x: data0.X, y: data0.Y, z: data0.Z) * (sign * ((sign.X * sign.Y) * sign.Z)));

        Rotation = Quaternion.Concatenate(
            value1: new Quaternion(vectorPart: axis, scalarPart: data0.W),
            value2: Rotation
        );

        return true;
    }
    /// <summary>Composes a <see cref="SdfOp.Scale"/>: the axes multiply into <see cref="Scale"/>, and a scale that is not
    /// a similarity marks the pose <see cref="Stretched"/>.</summary>
    /// <param name="data0">The instruction's first data vector.</param>
    public void Rescale(Vector4 data0) {
        Stretched |= !IsSimilarityScale(data0: data0);
        Scale *= new Vector3(x: data0.X, y: data0.Y, z: data0.Z);
    }
    /// <summary>Carries a local point to the chain frame.</summary>
    /// <param name="local">The point in the local frame.</param>
    /// <returns>The point in the chain frame.</returns>
    public readonly Vector3 Apply(Vector3 local) =>
        (Position + Vector3.Transform(rotation: Rotation, value: (local * Scale)));
}
