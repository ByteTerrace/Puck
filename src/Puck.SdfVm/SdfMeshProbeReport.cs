using System.Globalization;
using System.Numerics;

namespace Puck.SdfVm;

/// <summary>
/// One corner of the irradiance gather about a receiver, as <see cref="SdfMeshIrradiance.TryGather(Vector3, Vector3, Span{ValueTuple{int, int, int}}, Span{float}, Span{SdfMeshProbeReport}, out SdfMeshProbeSelection)"/>
/// reports it: the probe's record and the terms of its weight at the receiver.
/// </summary>
/// <param name="Cell">The corner's lattice cell.</param>
/// <param name="Position">Where the corner's probe stands, in world units: its cell's centre plus <paramref name="Offset"/>;
/// the centre alone while no probe is present.</param>
/// <param name="Present">Whether the window holds a traced probe of the cell.</param>
/// <param name="Invalid">Whether the probe lies inside geometry and takes no part in any gather.</param>
/// <param name="Offset">The probe's offset from its cell's centre, in metres; zero unless the trace moved it out of
/// geometry or off a face its centre lay on.</param>
/// <param name="Inside">The share of the probe's rays that met back faces where it stands, from zero to one.</param>
/// <param name="Passes">The relights the probe holds under the lighting it was last relit under.</param>
/// <param name="Sky">The mean over the probe's six cube faces of the sky its rays reach, from zero to one; its own
/// measurement, before FP16 packing.</param>
/// <param name="Luminance">The mean over the probe's six cube faces of the luminance the static geometry sends it, in
/// the views pass's units; its own measurement, before FP16 packing.</param>
/// <param name="Trilinear">The receiver's trilinear share of the corner, from zero to one.</param>
/// <param name="Facing">The smooth distance fade from zero on/behind the receiver's tangent plane to one half a spacing in
/// front of it.</param>
/// <param name="Visibility">The angular surface visibility of the pushed receiver from the probe, from zero to one.</param>
/// <param name="Front">Whether the probe lies in front of the receiver's surface.</param>
/// <param name="Weight">The weight the corner answers with, after facing and depth visibility and scaled by its stage's
/// share of the answer; zero where it does not answer.</param>
/// <param name="Level">The lattice level (0 finest) this corner belongs to.</param>
public readonly record struct SdfMeshProbeReport((int X, int Y, int Z) Cell, Vector3 Position, bool Present = false, bool Invalid = false, Vector3 Offset = default, float Inside = 0f,
    int Passes = 0, float Sky = 0f, float Luminance = 0f, float Trilinear = 0f, float Facing = 0f, float Visibility = 0f, bool Front = false, float Weight = 0f, int Level = 0) {
    /// <summary>Describes the corner on one line: its level, cell and position, then, for a present probe, its offset,
    /// inside share, validity, relights, cube readings and the terms of its weight.</summary>
    /// <returns>The line.</returns>
    public string Describe() {
        var head = string.Create(provider: CultureInfo.InvariantCulture, $"[world.probe: level={Level} cell=({Cell.X}, {Cell.Y}, {Cell.Z}) at=({Position.X:0.###}, {Position.Y:0.###}, {Position.Z:0.###})");

        if (!Present) { return (head + " absent]"); }

        var state = (Invalid ? "invalid" : ((Offset == Vector3.Zero) ? "valid" : "moved"));

        return string.Create(provider: CultureInfo.InvariantCulture,
            $"{head} offset=({Offset.X:0.###}, {Offset.Y:0.###}, {Offset.Z:0.###}) inside={Inside:0.###} {state} relights={Passes} sky={Sky:0.###} luminance={Luminance:0.###} trilinear={Trilinear:0.###} facing={Facing:0.###} visibility={Visibility:0.###} {(Front ? "front" : "behind")} weight={Weight:0.####}]");
    }
}
