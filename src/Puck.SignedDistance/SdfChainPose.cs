using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>The forward similarity a chain's rigid point operations invert: <c>world = Position + Rotation·(Scale·local)</c>.
/// The generic walk maps a point through each <see cref="SdfOp.Translate"/> (<c>p - t</c>), <see cref="SdfOp.Rotate"/>
/// (inverse rotation) and uniform <see cref="SdfOp.Scale"/> (<c>p / s</c>, every later candidate times <c>s</c>) in turn;
/// composing them here gives the same local point as <c>Rotation⁻¹·(world - Position) / Scale</c>. The skip spheres
/// carry a shape's bound forward through it, and the rigid plan packs its inverse as a leaf's pose, so the two read one
/// composition.</summary>
internal struct SdfChainPose {
    /// <summary>Gets the identity pose.</summary>
    public static SdfChainPose Identity => new() { Rotation = Quaternion.Identity, Scale = 1f };

    /// <summary>The local frame's origin in the chain frame.</summary>
    public Vector3 Position;
    /// <summary>The local frame's orientation in the chain frame.</summary>
    public Quaternion Rotation;
    /// <summary>The accumulated uniform scale: exactly 1 until a non-identity uniform scale.</summary>
    public float Scale;

    /// <summary>Gets whether the pose moves no point: no offset, rotation or scale.</summary>
    public readonly bool IsIdentity => ((Position == Vector3.Zero) && Rotation.IsIdentity && (Scale == 1f));

    /// <summary>Returns whether a <see cref="SdfOp.Scale"/> instruction's data is a uniform similarity: its three axes
    /// and its distance correction one positive value, so it divides the point and multiplies the distance by that value
    /// and commutes with every rotation. A non-uniform scale or a mirror (a negative axis) is not.</summary>
    /// <param name="data0">The instruction's first data vector.</param>
    /// <returns>Whether the scale is uniform.</returns>
    public static bool IsUniformScale(Vector4 data0) =>
        ((data0.X > 0f) && (data0.X == data0.Y) && (data0.Y == data0.Z) && (data0.Z == data0.W));

    /// <summary>Composes a <see cref="SdfOp.Translate"/>: its offset is authored in the scaled local frame, so it reaches
    /// the chain frame times <see cref="Scale"/> (exact when the scale is 1).</summary>
    /// <param name="data0">The instruction's first data vector.</param>
    public void Translate(Vector4 data0) =>
        Position += Vector3.Transform(
            rotation: Rotation,
            value: (new Vector3(x: data0.X, y: data0.Y, z: data0.Z) * Scale)
        );
    /// <summary>Composes a <see cref="SdfOp.Rotate"/>. A uniform scale commutes with it, so the scale stays a scalar.</summary>
    /// <param name="data0">The instruction's first data vector, the quaternion.</param>
    public void Rotate(Vector4 data0) =>
        Rotation = Quaternion.Concatenate(
            value1: new Quaternion(w: data0.W, x: data0.X, y: data0.Y, z: data0.Z),
            value2: Rotation
        );
    /// <summary>Composes a <see cref="SdfOp.Scale"/> when it is uniform (<see cref="IsUniformScale"/>).</summary>
    /// <param name="data0">The instruction's first data vector.</param>
    /// <returns>Whether the scale was uniform and composed; the pose is unchanged otherwise.</returns>
    public bool TryScale(Vector4 data0) {
        if (!IsUniformScale(data0: data0)) { return false; }
        Scale *= data0.W;
        return true;
    }
    /// <summary>Carries a local point to the chain frame.</summary>
    /// <param name="local">The point in the local frame.</param>
    /// <returns>The point in the chain frame.</returns>
    public readonly Vector3 Apply(Vector3 local) =>
        (Position + Vector3.Transform(rotation: Rotation, value: (local * Scale)));
}
