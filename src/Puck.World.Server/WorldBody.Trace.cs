using System.Buffers;
using System.Text;
using System.Text.Json;
using Puck.Maths;
using Puck.Physics.Motion;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    /// <summary>Returns the body's motion state as one <c>puck.body.trace.v1</c> JSON line (<c>body.trace</c>): its foot
    /// point and up, its yaw in radians, the planar velocity its drive holds (with any overlay and ballistic tangent) and
    /// its vertical velocity, metres a second, its facts, whether it stands, the normal of the ground its last step ended
    /// on and of the support its latest solve stood it on (and whether that support is an edge), where it is drawn and the
    /// ground line that places it there (<see cref="BodyGroundLine"/>), its contact phase's running witnesses by the names a rule reads them by
    /// (<see cref="WorldKinematicsVocabulary"/>: counts that only rise, so a reader differences two lines for a window,
    /// and times in seconds and lengths in metres), every timer in seconds, whether a timed move runs, the hold that holds
    /// it, and the kit values its motion is judged by (the walk speed its seat resolves, its step height, its ground snap
    /// and its slope shares). The line ends in a line feed.</summary>
    /// <param name="index">The body's population index.</param>
    /// <param name="tick">The tick the authority read it at.</param>
    /// <param name="rateHz">The world's simulation ticks a second, so a reader turns a tick's displacement into a
    /// speed.</param>
    /// <returns>The JSON line.</returns>
    public string DescribeTrace(int index, ulong tick, int rateHz) {
        var buffer = new ArrayBufferWriter<byte>();

        using (var json = new Utf8JsonWriter(bufferWriter: buffer)) {
            json.WriteStartObject();
            json.WriteString(propertyName: "schema", value: "puck.body.trace.v1");
            json.WriteNumber(propertyName: "tick", value: tick);
            json.WriteNumber(propertyName: "rate", value: rateHz);
            json.WriteNumber(propertyName: "body", value: index);
            Vector(json: json, name: "position", value: PoseSection.Position);
            Vector(json: json, name: "up", value: PoseSection.Up);
            json.WriteNumber(propertyName: "yaw", value: EulerRadians().Yaw);
            Vector(json: json, name: "planar", value: ((Motion.PlanarVelocity + Motion.OverlayVelocity) + Motion.BallisticTangent));
            json.WriteNumber(propertyName: "vertical", value: (double)Motion.VerticalVelocity);
            json.WriteString(propertyName: "facts", value: BodyFactVocabulary.Describe(facts: Facts));
            json.WriteBoolean(propertyName: "grounded", value: Motion.Grounded);

            Vector(json: json, name: "groundNormal", value: Motion.GroundNormal);
            if (DiagnosticSupport is { } support) {
                Vector(json: json, name: "supportNormal", value: support.Push.Normal);
                json.WriteBoolean(propertyName: "supportEdge", value: support.Push.IsEdge);
            }
            Vector(json: json, name: "shown", value: PresentedFixedPosition);
            json.WriteStartObject(propertyName: "line");
            json.WriteNumber(propertyName: "offset", value: (double)Motion.GroundLine.Offset);
            json.WriteNumber(propertyName: "grade", value: (double)Motion.GroundLine.Grade);
            json.WriteNumber(propertyName: "run", value: (double)Motion.GroundLine.Run);
            json.WriteNumber(propertyName: "height", value: (double)Motion.GroundLine.Height);
            json.WriteNumber(propertyName: "extent", value: (double)Motion.GroundLine.Extent);
            json.WriteString(propertyName: "kind", value: Motion.GroundLine.Kind.ToString());
            json.WriteEndObject();

            json.WriteStartObject(propertyName: "kinematics");

            foreach (var witness in Enum.GetValues<WorldKinematicsWitness>()) {
                var raw = Motion.Kinematics.CellValue(witness: witness);

                if (WorldKinematicsVocabulary.KindOf(witness: witness) == CellKind.Int) {
                    json.WriteNumber(propertyName: WorldKinematicsVocabulary.NameOf(witness: witness), value: raw);
                } else {
                    json.WriteNumber(propertyName: WorldKinematicsVocabulary.NameOf(witness: witness), value: (double)FixedQ4816.FromRawBits(value: raw));
                }
            }

            json.WriteEndObject();
            json.WriteStartObject(propertyName: "timers");

            for (var slot = 0; (slot < m_actionStateDefinitions.Length); slot++) {
                if (m_actionStateDefinitions[slot].Kind == ActionStateKind.Timer) {
                    json.WriteNumber(propertyName: m_actionStateDefinitions[slot].Name,
                        value: (double)FixedTickConversion.SecondsOf(ratePerSecond: FixedTickConversion.TicksPerSecond, ticks: StateTimer(slot: slot)));
                }
            }

            json.WriteEndObject();
            json.WriteBoolean(propertyName: "timedMove", value: Motion.TimedMove.IsActive);

            if (HoldName is { } hold) {
                json.WriteString(propertyName: "hold", value: hold);
            }

            json.WriteStartObject(propertyName: "kit");
            json.WriteString(propertyName: "name", value: KitName);
            json.WriteNumber(propertyName: "speed", value: (double)EffectiveMoveSpeed);
            json.WriteNumber(propertyName: "stepHeight", value: (double)StepHeight);
            json.WriteNumber(propertyName: "groundSnap", value: (double)GroundSnap);
            json.WriteNumber(propertyName: "climb", value: (double)(m_tuning.Slope?.Climb ?? FixedQ4816.One));
            json.WriteNumber(propertyName: "descend", value: (double)(m_tuning.Slope?.Descend ?? FixedQ4816.One));
            json.WriteEndObject();
            json.WriteEndObject();
        }

        return (Encoding.UTF8.GetString(bytes: buffer.WrittenSpan) + "\n");

        static void Vector(Utf8JsonWriter json, string name, FixedVector3 value) {
            json.WriteStartArray(propertyName: name);
            json.WriteNumberValue(value: (double)value.X);
            json.WriteNumberValue(value: (double)value.Y);
            json.WriteNumberValue(value: (double)value.Z);
            json.WriteEndArray();
        }
    }
}
