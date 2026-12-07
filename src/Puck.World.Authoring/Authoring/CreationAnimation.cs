using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Assets.Documents;

namespace Puck.World.Authoring;

/// <summary>
/// One named animation driver a creation declares: a scalar signal read off the body the creation is stamped on,
/// times a cadence, gated by a conjunction of condition tokens. A driver yields a phase φ and an eased weight w ∈ [0, 1]; a shape's
/// <see cref="ShapeSwingDocument"/>/<see cref="ShapeSlideDocument"/> facets name a driver and turn (φ, w) into a
/// rotation or a translation. Three composable parts — driver (signal + gate), waveform, joint — cover a walker's
/// limbs, a wheel, a rotor, a tail, and a bobbing hull without any of them being named in engine code.
/// </summary>
/// <param name="Name">The driver's name, unique within the creation — the spelling a facet's <c>driver</c> member
/// resolves against.</param>
/// <param name="Signal">One of <see cref="SignalPlanarTravel"/>, <see cref="SignalTravel"/>,
/// <see cref="SignalTime"/>, <see cref="SignalSpeed"/>, <see cref="SignalVerticalSpeed"/>,
/// <see cref="SignalTurnRate"/>, <see cref="SignalTravelDirection"/>, <see cref="SignalLateralAcceleration"/>,
/// <see cref="SignalForwardAcceleration"/>, a state cell (<c>state.&lt;row&gt;[.&lt;key&gt;]</c>, whose numeric value at the frame's tick is the phase times the cadence), or a
/// <see cref="SignalDriverPrefix"/> earlier driver. The first three integrate: φ accumulates <see cref="Cadence"/> ×
/// the signal's per-frame delta while w &gt; 0, and wraps modulo 2π so a wheel spins forever without losing precision.
/// The rest are instantaneous: φ is set to <see cref="Cadence"/> × the current value (through <see cref="Dynamics"/>
/// when one is named), so a facet reading them tracks rather than cycles.</param>
/// <param name="Cadence">The signal-to-phase gain: radians per metre for the travel signals, radians per second for
/// <see cref="SignalTime"/>, radians per metre-per-second for <see cref="SignalSpeed"/>/<see cref="SignalVerticalSpeed"/>,
/// radians per radian-per-second for <see cref="SignalTurnRate"/>, radians per radian for
/// <see cref="SignalTravelDirection"/>, and radians per metre-per-second-squared for the acceleration signals.
/// Magnitude at most <see cref="MaxCadence"/>.</param>
/// <param name="When">The gate: every token must hold for the driver's weight to ease toward 1 (it eases
/// toward 0 otherwise, using the authored blend times or <see cref="WeightSeconds"/> by default, so a limb returns
/// to rest instead of freezing mid-stride).
/// Authored as one token or an array of them — a bare string reads as a one-token gate and canonicalizes to the
/// array form. A token is a <c>Puck.Physics.Motion.BodyFacts</c> member name, <see cref="WhenAlways"/>,
/// <see cref="TokenMoving"/>, or <see cref="TokenStill"/>; null is ungated. At most <see cref="MaxGateTokens"/>.
/// A token no consumer can resolve gates the driver permanently off.</param>
/// <param name="BlendInSeconds">The exponential time constant in seconds the weight rises over (the gate opening, or
/// a <see cref="WeightBy"/> level climbing); null uses <see cref="WeightSeconds"/>. Finite and non-negative; zero
/// applies immediately on the next positive frame delta.</param>
/// <param name="BlendOutSeconds">The exponential time constant in seconds the weight falls over (the gate releasing, or
/// a <see cref="WeightBy"/> level dropping), on the same terms as <paramref name="BlendInSeconds"/>. Independent release
/// timing lets a mechanism settle after a quick body response.</param>
/// <param name="Dynamics">The containing world's <c>dynamics</c> row (natural frequency, damping, initial response)
/// an instantaneous signal's phase follows through, or null to track the signal exactly. A hip that trails a turn and
/// overshoots as it settles, a lean that builds and relaxes, and a pose that eases toward a new level are one signal
/// read through a second-order response. Refused on an integrating signal and on a <see cref="SignalDriverPrefix"/>
/// signal, whose phase is a running cycle rather than a level; the world validator refuses a name its
/// <c>dynamics</c> section does not declare.</param>
/// <param name="CadenceBy">Scales <see cref="Cadence"/> each frame by the product of one or more curves, each of an
/// earlier driver's phase, or null to keep it fixed; authored as one curve or an array of them, as
/// <see cref="WeightBy"/> is. A stride on planar travel that takes its radians per metre from a curve of the body's speed
/// lengthens its stride as the body speeds up, so its step rate rises less than its speed does; a second curve of the
/// travel direction shortens it for a sidestep.</param>
/// <param name="WeightBy">Sets the level the weight eases toward while the gate holds: the product of one or more curves,
/// each of an earlier driver's phase and clamped to [0, 1], or null for 1. Authored as one curve or an array of them;
/// a single curve canonicalizes to the array form. Two drivers reading one stride's phase through
/// <see cref="SignalDriverPrefix"/>, one weighted by a falling curve of speed and one by a rising one, cross-fade a walk
/// into a run without their legs ever leaving step; a second curve of the travel direction blends a forward stride
/// with a sidestep and a backpedal the same way, so a cycle authored for each direction plays where the body
/// travels.</param>
/// <param name="Parts">The driver's mask: ids of the creation's parts (<see cref="CreationPartDocument"/>). The driver's
/// swings, slides and clip poses play only on shapes those parts cover, and a replacing driver reduces earlier drivers
/// only there. Null is the shapes the driver itself poses.</param>
/// <param name="Mode">How the driver layers: <see cref="ModeAdd"/> (null) adds its motion to the drivers before it;
/// <see cref="ModeReplace"/> also scales every driver declared before it by one minus its weight on the shapes its mask
/// covers, so a stance takes the arms from the gait without the gait knowing (<see cref="CreationRig.Share"/>).</param>
/// <param name="Lead">The name of a world input channel a state-cell signal may be guessed from (null = none). On a
/// client that presents for exactly one seat, which controls the body, while one of that seat's own edges on the channel
/// has been taken in by a tick and its answer has not yet been presented, and for no longer than
/// <see cref="LeadSeconds"/>, the phase follows the seat's own level on the channel in place of the cell. It changes
/// only that seat's picture, never what the authority computes. The channel must be a button or an axis.</param>
/// <param name="LeadSeconds">How long, in seconds, an unanswered guess may show (null =
/// <see cref="DefaultLeadSeconds"/>). Finite and positive; meaningful only with <see cref="Lead"/>.</param>
/// <param name="Limit">The largest magnitude an instantaneous signal reads, in the signal's own units, before its
/// cadence and <see cref="Dynamics"/> (null = unlimited): a hip that trails an ordinary turn but must not wind itself
/// round a pivot reads its turn rate through a limit, as a body's own reach bounds how far it leans. Finite and positive;
/// refused on an integrating signal and on a <see cref="SignalDriverPrefix"/> signal.</param>
/// <param name="Range">The signal's values <c>[from, to]</c> that read as zero and one, before its cadence (null =
/// the signal as it is): the reading is <c>(signal − from) / (to − from)</c>, after <see cref="Limit"/>, held at zero
/// and one beyond them. A move's
/// countdown, <c>state.bodyState.&lt;timer&gt;</c> read over <c>[its seconds, 0]</c>, reads the share of the move
/// gone, so a progress layer plays from the move's start to its end at whatever moment a frame presents. Two finite,
/// different numbers, literal; refused on an integrating signal and on a <see cref="SignalDriverPrefix"/>
/// signal.</param>
public sealed record CreationDriverDocument(
    string Name,
    string Signal,
    DocumentScalar Cadence,
    [property: JsonConverter(typeof(DriverGateJsonConverter)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? When = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? BlendInSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? BlendOutSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Dynamics = null,
    [property: JsonConverter(typeof(DriverCurvesJsonConverter)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CreationDriverCurveDocument>? CadenceBy = null,
    [property: JsonConverter(typeof(DriverCurvesJsonConverter)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<CreationDriverCurveDocument>? WeightBy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Parts = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Mode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Lead = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? LeadSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Limit = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector2? Range = null
) {
    /// <summary>Returns what a signal reads as before the driver's cadence: clamped to plus or minus
    /// <see cref="Limit"/> when one is authored, then mapped through <see cref="Range"/> onto <c>[0, 1]</c> when one
    /// is.</summary>
    /// <param name="signal">The signal's value, in its own units.</param>
    /// <returns>The reading.</returns>
    public float Reading(float signal) {
        var limited = ((Limit is { } limit) ? Math.Clamp(value: signal, min: -limit, max: limit) : signal);

        return ((Range is { Reference: null, Value: var range })
            ? Math.Clamp(value: ((limited - range.X) / (range.Y - range.X)), min: 0f, max: 1f)
            : limited);
    }
    /// <summary>The seconds an unanswered guess may show when <see cref="LeadSeconds"/> is not authored.</summary>
    public const float DefaultLeadSeconds = 0.25f;
    /// <summary>The layering mode that adds a driver's motion to the drivers before it, the default.</summary>
    public const string ModeAdd = "add";
    /// <summary>The layering mode that fades the drivers declared before a driver by its weight, on its mask.</summary>
    public const string ModeReplace = "replace";
    /// <summary>The largest signal-to-phase gain magnitude.</summary>
    public const float MaxCadence = 256f;
    /// <summary>The most tokens a gate carries — a gate is a conjunction of independent conditions, and four is
    /// already more than any authored rig needs.</summary>
    public const int MaxGateTokens = 4;
    /// <summary>Planar (horizontal) rendered travel, metres — a stride that a ramp's rise must not charge.</summary>
    public const string SignalPlanarTravel = "planarTravel";
    /// <summary>The body's rendered ground speed, metres per second: planar, so a jump, a fall or a climb reads
    /// zero.</summary>
    public const string SignalSpeed = "speed";
    /// <summary>The prefix of a driver signal: <c>driver.&lt;name&gt;</c> sets the phase to the cadence times the phase
    /// an earlier driver reached this frame, so a walk set and a run set of swings, or a bob at twice the step rate,
    /// ride one stride and never leave step with it. Its weight is its own gate's; it refuses
    /// <see cref="Dynamics"/>, since it copies a running cycle.</summary>
    public const string SignalDriverPrefix = "driver.";
    /// <summary>Elapsed presentation time, seconds — the signal a rotor or an idle breath rides.</summary>
    public const string SignalTime = "time";
    /// <summary>Total rendered travel, metres — the climb signal (a wall-riding body has no planar component worth
    /// reading).</summary>
    public const string SignalTravel = "travel";
    /// <summary>The body's rendered yaw rate about world up, radians per second; positive turns right-handed about
    /// +Y.</summary>
    public const string SignalTurnRate = "turnRate";
    /// <summary>The body's rendered vertical speed, metres per second; positive rises.</summary>
    public const string SignalVerticalSpeed = "verticalSpeed";
    /// <summary>The direction of the body's eased planar travel relative to its rendered facing, radians in (−π, π]:
    /// 0 runs forward, π backpedals, and a positive angle travels to the body's left (right-handed about +Y, the sense
    /// <see cref="SignalTurnRate"/> uses). The travel is eased in the body's own frame over <see cref="WeightSeconds"/>,
    /// so a stick sweep turns it over a few frames, and it holds its last direction while the body stands still. A hip
    /// turned into a forward diagonal, a stride plane steered to a sidestep, and a gait run backward read it.</summary>
    public const string SignalTravelDirection = "travelDirection";
    /// <summary>The body's eased planar acceleration across its rendered facing, metres per second squared, positive
    /// toward the body's left. A run curving left accelerates left by speed × turn rate, so a lean into a turn reads
    /// this; so does the sway of a strafe starting or stopping.</summary>
    public const string SignalLateralAcceleration = "lateralAcceleration";
    /// <summary>The body's eased planar acceleration along its rendered facing, metres per second squared, positive
    /// forward: positive as a run starts and negative as it brakes, the lean into a start and back out of a
    /// stop.</summary>
    public const string SignalForwardAcceleration = "forwardAcceleration";
    /// <summary>The client-derived gate token holding while the body's eased rendered speed is above
    /// <c>Puck.World.Client.WorldGaitDrivers.MovingSpeed</c> — a presentation predicate, not a sim fact, so a
    /// walker's stride returns its limbs to rest when the body stops without the simulation publishing anything.</summary>
    public const string TokenMoving = "moving";
    /// <summary>The negation of <see cref="TokenMoving"/>.</summary>
    public const string TokenStill = "still";
    /// <summary>The exponential time constant a driver's weight eases toward its gate over, seconds.</summary>
    public const float WeightSeconds = 0.15f;
    /// <summary>The ungated <see cref="When"/> token, refused alongside any other token: a conjunction with "no
    /// condition" says nothing the other tokens do not. KEEP IN SYNC with
    /// <c>Puck.Physics.Motion.BodyFactVocabulary.Always</c>, the resolver on the consuming side — this document family
    /// carries fact names as tokens because it does not reference the simulation's motion vocabulary.</summary>
    public const string WhenAlways = "always";

    /// <summary>Returns whether a signal accumulates into its phase (as opposed to setting it outright).</summary>
    /// <param name="signal">The signal name.</param>
    /// <returns><see langword="true"/> for <see cref="SignalPlanarTravel"/>, <see cref="SignalTravel"/>, and
    /// <see cref="SignalTime"/>.</returns>
    public static bool Integrates(string? signal) => (signal is (SignalPlanarTravel or SignalTravel or SignalTime));
    /// <summary>Returns whether a signal name is recognized.</summary>
    /// <param name="signal">The signal name.</param>
    /// <returns><see langword="true"/> when the name is one of the nine body signals, a state-cell signal, or a driver
    /// signal.</returns>
    public static bool IsSignal(string? signal) => (Integrates(signal: signal) || (signal is (SignalSpeed or SignalVerticalSpeed or SignalTurnRate or SignalTravelDirection or SignalLateralAcceleration or SignalForwardAcceleration)) || IsStateSignal(signal: signal) || TryDriverSignal(
        name: out _,
        signal: signal
    ));
    /// <summary>Returns the driver a <see cref="SignalDriverPrefix"/> signal reads.</summary>
    /// <param name="signal">The signal name.</param>
    /// <param name="name">The named driver, or empty.</param>
    /// <returns><see langword="true"/> for a non-empty <see cref="SignalDriverPrefix"/> form.</returns>
    public static bool TryDriverSignal(string? signal, out string name) {
        var named = TryDriverSignalName(
            name: out var span,
            signal: signal
        );

        name = (named ? span.ToString() : string.Empty);

        return named;
    }
    /// <summary>Returns the driver a <see cref="SignalDriverPrefix"/> signal reads as a slice of the signal, without
    /// allocating.</summary>
    /// <param name="signal">The signal name.</param>
    /// <param name="name">The named driver, or empty.</param>
    /// <returns><see langword="true"/> for a non-empty <see cref="SignalDriverPrefix"/> form.</returns>
    public static bool TryDriverSignalName(string? signal, out ReadOnlySpan<char> name) {
        name = default;

        if (
            (signal is not { } named) ||
            !named.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: SignalDriverPrefix
        ) ||
            (named.Length <= SignalDriverPrefix.Length)
        ) {
            return false;
        }

        name = named.AsSpan(start: SignalDriverPrefix.Length);

        return true;
    }
    /// <summary>Returns whether a signal names a state cell.</summary>
    /// <param name="signal">The signal name.</param>
    public static bool IsStateSignal(string? signal) =>
        DocumentIdentifier.IsCellReference(value: signal);
}
/// <summary>
/// A curve of an earlier driver's phase, the way a driver's <see cref="CreationDriverDocument.CadenceBy"/> and
/// <see cref="CreationDriverDocument.WeightBy"/> read one signal through another: the value is the height (Z) of the
/// containing world's <c>curves</c> row where its X equals <see cref="Driver"/>'s phase, held at the end knots outside
/// the row's span. The named driver's cadence scales its signal onto the curve's X, and its <c>dynamics</c> smooths it.
/// </summary>
/// <param name="Driver">A driver declared before the one this curve modulates.</param>
/// <param name="Curve">The world's <c>curves</c> row: open and drawn left to right, each knot further along X than the
/// last with its tangent pointing toward +X. The world validator refuses a row that is not.</param>
public sealed record CreationDriverCurveDocument(
    string Driver,
    string Curve
);
/// <summary>Reads a driver's <see cref="CreationDriverDocument.CadenceBy"/> or <see cref="CreationDriverDocument.WeightBy"/> as either one curve or an array of them, and
/// always writes the array, as <see cref="DriverGateJsonConverter"/> does for a gate.</summary>
public sealed class DriverCurvesJsonConverter : JsonConverter<IReadOnlyList<CreationDriverCurveDocument>> {
    /// <inheritdoc/>
    public override IReadOnlyList<CreationDriverCurveDocument>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        var info = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<CreationDriverCurveDocument>)options.GetTypeInfo(type: typeof(CreationDriverCurveDocument));

        if (reader.TokenType == JsonTokenType.StartObject) {
            return [(JsonSerializer.Deserialize(jsonTypeInfo: info, reader: ref reader) ?? throw new JsonException(message: "a weightBy curve is an object."))];
        }

        if (reader.TokenType != JsonTokenType.StartArray) {
            throw new JsonException(message: "weightBy is one curve or an array of curves.");
        }

        var curves = new List<CreationDriverCurveDocument>();

        while (reader.Read()) {
            if (reader.TokenType == JsonTokenType.EndArray) {
                return curves;
            }

            curves.Add(item: (JsonSerializer.Deserialize(jsonTypeInfo: info, reader: ref reader) ?? throw new JsonException(message: "a weightBy curve is an object.")));
        }

        throw new JsonException(message: "a weightBy array is unterminated.");
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, IReadOnlyList<CreationDriverCurveDocument> value, JsonSerializerOptions options) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        ArgumentNullException.ThrowIfNull(argument: value);

        var info = (System.Text.Json.Serialization.Metadata.JsonTypeInfo<CreationDriverCurveDocument>)options.GetTypeInfo(type: typeof(CreationDriverCurveDocument));

        writer.WriteStartArray();

        foreach (var curve in value) {
            JsonSerializer.Serialize(jsonTypeInfo: info, value: curve, writer: writer);
        }

        writer.WriteEndArray();
    }
}
/// <summary>Reads a driver's gate as either one token or an array of them, and always writes the array — the
/// single-token spelling stays authorable while every consumer past the parse sees one shape.</summary>
public sealed class DriverGateJsonConverter : JsonConverter<IReadOnlyList<string>> {
    /// <inheritdoc/>
    public override IReadOnlyList<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) {
        if (reader.TokenType == JsonTokenType.String) {
            return [(reader.GetString() ?? string.Empty)];
        }

        if (reader.TokenType != JsonTokenType.StartArray) {
            throw new JsonException(message: "a driver gate is one token or an array of tokens.");
        }

        var tokens = new List<string>();

        while (reader.Read()) {
            if (reader.TokenType == JsonTokenType.EndArray) {
                return tokens;
            }

            if (reader.TokenType != JsonTokenType.String) {
                throw new JsonException(message: "a driver gate token is a string.");
            }

            tokens.Add(item: (reader.GetString() ?? string.Empty));
        }

        throw new JsonException(message: "a driver gate array is unterminated.");
    }
    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options) {
        ArgumentNullException.ThrowIfNull(argument: writer);
        ArgumentNullException.ThrowIfNull(argument: value);
        writer.WriteStartArray();

        foreach (var token in value) {
            writer.WriteStringValue(value: token);
        }

        writer.WriteEndArray();
    }
}
/// <summary>The waveform a swing or slide maps its driver's phase through — the artist's control over the shape of a
/// motion, separate from what drives it and where it hinges.</summary>
public static class CreationWave {
    /// <summary>The constant waveform: 1 whatever the argument, so the facet reads <c>amplitude · w</c> — a pose the
    /// driver's weight blends in while its gate holds (arms raised while climbing, a crouch while sneaking) rather
    /// than a cycle.</summary>
    public const string Constant = "constant";
    /// <summary>The authored waveform: <c>curve:&lt;row name&gt;</c> samples the containing world's <c>curves</c> row
    /// by arc fraction — the argument's fraction of a turn maps onto the row's arc length, and the sampled Z is the
    /// value — so a path drawn left to right in the XZ plane is the shape of the motion. The world validator refuses
    /// a name its <c>curves</c> section does not declare.</summary>
    public const string CurvePrefix = "curve:";
    /// <summary>The positive lobe of <see cref="Sine"/>: <c>max(0, sin(argument))</c>, zero for half of every cycle.
    /// A knee or an elbow bends one way only, so its swing takes this waveform and a phase that puts the lobe on
    /// the swing-through.</summary>
    public const string HalfSine = "halfSine";
    /// <summary>The identity waveform: the argument itself, unbounded. A wheel or a rotor takes amplitude 1 and this
    /// waveform, so the cadence alone reads as radians per metre or radians per second.</summary>
    public const string Linear = "linear";
    /// <summary>The default waveform: <c>sin(argument)</c>.</summary>
    public const string Sine = "sine";

    /// <summary>Evaluates a waveform.</summary>
    /// <param name="wave">The waveform name, or null for <see cref="Sine"/>.</param>
    /// <param name="argument">The driver phase plus the facet's own phase offset, radians.</param>
    /// <returns>The waveform's value — in [-1, 1] for <see cref="Sine"/>, in [0, 1] for <see cref="HalfSine"/>,
    /// unbounded for <see cref="Linear"/>.</returns>
    public static float Evaluate(string? wave, float argument) => wave switch {
        Linear => argument,
        Constant => 1f,
        HalfSine => MathF.Max(
        x: 0f,
        y: MathF.Sin(x: argument)
    ),
        _ => MathF.Sin(x: argument),
    };
    /// <summary>Returns whether a waveform name is one this engine evaluates.</summary>
    /// <param name="wave">The waveform name, or null for <see cref="Sine"/>.</param>
    /// <returns><see langword="true"/> for null, <see cref="Sine"/>, <see cref="HalfSine"/>, <see cref="Linear"/>,
    /// and a <see cref="CurvePrefix"/> form naming a row (the world resolves the row).</returns>
    public static bool IsEvaluable(string? wave) => ((wave is (null or Sine or HalfSine or Linear or Constant)) || TryCurveName(
        name: out _,
        wave: wave
    ));
    /// <summary>Returns the curve row a <c>curve:&lt;row&gt;</c> waveform names.</summary>
    /// <param name="wave">The waveform name.</param>
    /// <param name="name">The row name, or empty.</param>
    /// <returns><see langword="true"/> for a non-empty <see cref="CurvePrefix"/> form.</returns>
    public static bool TryCurveName(string? wave, out string name) {
        name = string.Empty;

        if (
            (wave is not { } named) ||
            !named.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: CurvePrefix
        ) ||
            (named.Length <= CurvePrefix.Length)
        ) {
            return false;
        }

        name = named[CurvePrefix.Length..];

        return true;
    }
}
/// <summary>
/// One driver-fed rotation authored on a <see cref="ShapeDocument"/>: the shape turns about <see cref="Axis"/> at
/// <see cref="Pivot"/> by <c>amplitude · wave(φ + phase) · w</c>. Presentation-only — nothing downstream of the
/// dynamic transform buffer reads it, so the SDF program, the analytic colliders, the compiled solid field, and every
/// simulation value are untouched by an authored swing.
/// </summary>
/// <param name="Driver">The <see cref="CreationDriverDocument.Name"/> supplying (φ, w). An unresolvable name is
/// refused at canonicalization.</param>
/// <param name="Pivot">The joint the shape turns about, in the creation's frame — a shoulder or a hip, not the shape's own centre.</param>
/// <param name="Axis">The rotation axis, in the creation's frame; normalized at canonicalization. A positive
/// angle turns right-handed about it.</param>
/// <param name="Amplitude">The peak angle in radians, magnitude at most <see cref="MaxAmplitude"/>. A negative
/// amplitude mirrors the swing, which is how a limb on the body's other side reads.</param>
/// <param name="Phase">The phase offset added to the driver's phase, radians (null = 0) — how two limbs on one driver
/// are put out of step (contralateral arms differ by π).</param>
/// <param name="Wave">The waveform name (null = <see cref="CreationWave.Sine"/>); see
/// <see cref="CreationWave"/>.</param>
public sealed record ShapeSwingDocument(
    string Driver,
    DocumentVector3 Pivot,
    DocumentVector3 Axis,
    DocumentScalar Amplitude,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentScalar? Phase = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Wave = null
) {
    /// <summary>The largest peak angle magnitude, radians — a half turn, past which a limb passes through its own
    /// body. It does not bound a <see cref="CreationWave.Linear"/> swing's angle, which the unbounded waveform
    /// carries.</summary>
    public const float MaxAmplitude = MathF.PI;

    /// <summary>Composes this swing onto a shape's creation-space rest pose. Both arguments and both results are
    /// engine-frame creation-space values, before the placement's uniform scale — a uniform scale commutes with a
    /// rotation about a scaled pivot, so applying it afterwards is the same pose.</summary>
    /// <param name="angle">The signed angle in radians (<c>amplitude · wave(φ + phase) · w</c>).</param>
    /// <param name="position">The shape's position; replaced by the position turned about <see cref="Pivot"/>.</param>
    /// <param name="rotation">The shape's orientation; replaced by the swing pre-multiplied onto it.</param>
    public void Compose(float angle, ref Vector3 position, ref Quaternion rotation) {
        var swing = Quaternion.CreateFromAxisAngle(
            angle: angle,
            axis: Axis.Value
        );
        var pivot = Pivot.Value;

        position = (pivot + Vector3.Transform(
            rotation: swing,
            value: (position - pivot)
        ));
        rotation = (swing * rotation);
    }
}
/// <summary>
/// One driver-fed translation authored on a <see cref="ShapeDocument"/>: the shape slides along <see cref="Axis"/> by
/// <c>amplitude · wave(φ + phase) · w</c> — a piston, a hull's bob, a breathing chest. Presentation-only on the same
/// terms as <see cref="ShapeSwingDocument"/>.
/// </summary>
/// <param name="Driver">The <see cref="CreationDriverDocument.Name"/> supplying (φ, w). An unresolvable name is
/// refused at canonicalization.</param>
/// <param name="Axis">The slide direction, in the creation's frame; normalized at canonicalization.</param>
/// <param name="Amplitude">The peak offset in creation units, magnitude at most <see cref="MaxAmplitude"/>.</param>
/// <param name="Phase">The phase offset added to the driver's phase, radians (null = 0).</param>
/// <param name="Wave">The waveform name (null = <see cref="CreationWave.Sine"/>); see
/// <see cref="CreationWave"/>.</param>
public sealed record ShapeSlideDocument(
    string Driver,
    DocumentVector3 Axis,
    DocumentScalar Amplitude,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentScalar? Phase = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Wave = null
) {
    /// <summary>The largest peak offset magnitude, creation units — a shape's reach bound is the un-slid geometry's,
    /// so a slide past this would leave its own placement's render bound.</summary>
    public const float MaxAmplitude = 4f;

    /// <summary>Composes this slide onto a shape's creation-space rest position, before the placement's uniform
    /// scale.</summary>
    /// <param name="offset">The signed offset (<c>amplitude · wave(φ + phase) · w</c>).</param>
    /// <param name="position">The shape's position; displaced along <see cref="Axis"/>.</param>
    public void Compose(float offset, ref Vector3 position) => position += (Axis.Value * offset);
}
