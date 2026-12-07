using System.Numerics;
using Puck.Maths;
using AddressUse = Puck.State.Rules.AddressUse;
using CompiledCellRef = Puck.State.Rules.CompiledCellRef;
using CompiledProgram = Puck.State.Rules.CompiledProgram;
using EvaluationFrame = Puck.State.Rules.EvaluationFrame;
using OperandAddress = Puck.State.Rules.OperandAddress;
using RuleCompiler = Puck.State.Rules.RuleCompiler;
using RuleDataflow = Puck.State.Rules.RuleDataflow;
using RuleOperand = Puck.State.Rules.RuleOperand;

namespace Puck.World;

/// <summary>What a <see cref="WorldCurveOperand"/> reads of its curve.</summary>
public enum WorldCurveReading : byte {
    /// <summary>One axis of the point at an arc distance (<see cref="WorldRuleFacts.CurvePointPrefix"/>).</summary>
    Point,
    /// <summary>One axis of the unit tangent at an arc distance (<see cref="WorldRuleFacts.CurveDirectionPrefix"/>).</summary>
    Direction,
    /// <summary>The whole arc length (<see cref="WorldRuleFacts.CurveLengthPrefix"/>).</summary>
    Length,
    /// <summary>The arc distance at an authored point (<see cref="WorldRuleFacts.CurveStationPrefix"/>).</summary>
    Station,
}
/// <summary>A rule's read of a <c>curves</c> row: a point or unit tangent at an arc distance along it, its whole
/// length, or the distance at one of its authored points, each a <see cref="FixedQ4816"/> in metres. It samples the row's one compiled form
/// (<see cref="WorldCurveRow.Compiled"/>) through <see cref="CompiledCurvatureSpline.Evaluate"/>, the sampler the camera
/// <c>path</c> op and the producer's <c>curve</c> target share, so a read is exact in fixed point and allocates nothing.
/// The distance is a fixed-point program lowered into the enclosing program, arriving as this operand's one address
/// as its raw Q48.16 bits. The compiled curve is held from the definition the rule compiled against: the compile reads
/// the <c>curves</c> section, so a retuned row recompiles the rules that read it.</summary>
public sealed class WorldCurveOperand : RuleOperand {
    private readonly OperandAddress[] m_addresses;
    private readonly long m_cost;
    // The station a Station reading answers, fixed when the rule compiles.
    private readonly FixedQ4816 m_station;

    /// <summary>Initializes a new instance of the <see cref="WorldCurveOperand"/> class.</summary>
    /// <param name="curve">The compiled curve the operand samples.</param>
    /// <param name="reading">What the operand reads.</param>
    /// <param name="axis">The world axis a point or direction reads: <c>0</c>, <c>1</c> or <c>2</c> for x, y and z;
    /// the authored point a <see cref="WorldCurveReading.Station"/> reads, from <c>0</c> to the curve's segment count;
    /// ignored for <see cref="WorldCurveReading.Length"/>.</param>
    /// <param name="distance">The fixed-point program computing the arc distance per read, or <see langword="null"/>
    /// for <see cref="WorldCurveReading.Length"/> and <see cref="WorldCurveReading.Station"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="curve"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A <see cref="WorldCurveReading.Station"/>'s point lies outside the
    /// curve.</exception>
    public WorldCurveOperand(CompiledCurvatureSpline curve, WorldCurveReading reading, int axis, CompiledProgram? distance) : base(valueKind: CellKind.Fixed) {
        ArgumentNullException.ThrowIfNull(argument: curve);

        m_station = ((reading == WorldCurveReading.Station) ? curve.KnotStation(index: axis) : default);
        Axis = axis;
        Curve = curve;
        DistanceFrom = ((distance is null)
            ? null
            : new CompiledCellRef(
                Key: default,
                Program: distance,
                RowOrdinal: -1
            ));
        Reading = reading;
        m_addresses = OperandAddress.List(
            first: DistanceFrom,
            use: AddressUse.Index
        );

        // A sample bisects the segment stations and then one segment's arc table before its de Casteljau steps.
        var panels = 1;

        for (var index = 0; (index < curve.SegmentCount); index++) {
            panels = Math.Max(val1: panels, val2: curve.GetSegment(index: index).ArcTable.Length);
        }

        m_cost = ((reading is WorldCurveReading.Length or WorldCurveReading.Station)
            ? 1L
            : (((long)BitOperations.Log2(value: ((uint)curve.SegmentCount) | 1u) + BitOperations.Log2(value: ((uint)panels))) + 8L));
    }

    /// <inheritdoc/>
    public override ReadOnlySpan<OperandAddress> Addresses => m_addresses;
    /// <summary>Gets the world axis a point or direction reads: <c>0</c>, <c>1</c> or <c>2</c> for x, y and z.</summary>
    public int Axis { get; }
    /// <summary>Gets the compiled curve the operand samples.</summary>
    public CompiledCurvatureSpline Curve { get; }
    /// <summary>Gets the address the arc distance is computed through per read, or <see langword="null"/> for a
    /// length.</summary>
    public CompiledCellRef? DistanceFrom { get; }
    /// <summary>Gets what the operand reads.</summary>
    public WorldCurveReading Reading { get; }

    /// <summary>Returns the reading a reserved channel's name spells.</summary>
    /// <param name="channel">The channel's name without its reserved prefix, or <see langword="null"/>.</param>
    /// <returns>The reading, or <see langword="null"/> for a channel that reads no curve.</returns>
    public static WorldCurveReading? ReadingOf(string? channel) => channel switch {
        "curvePoint" => WorldCurveReading.Point,
        "curveDirection" => WorldCurveReading.Direction,
        "curveLength" => WorldCurveReading.Length,
        "curveStation" => WorldCurveReading.Station,
        _ => null,
    };
    /// <summary>Compiles a curve channel against the document's <c>curves</c> section.</summary>
    /// <param name="call">The channel as a call.</param>
    /// <param name="name">The channel's spelling, which a refusal quotes.</param>
    /// <param name="reading">What the channel reads, from <see cref="ReadingOf"/>.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="world">The compile context.</param>
    /// <returns>The operand.</returns>
    /// <exception cref="RuleException">The channel names no declared curve row, its row does not compile, its axis is
    /// not x, y or z, its distance is missing or not an expression, or a station's point is not a whole number naming one
    /// of the curve's points (<see cref="WorldRuleRefusal.CurveMalformed"/>).</exception>
    public static WorldCurveOperand Compile(ChannelCall call, string name, WorldCurveReading reading, string ruleName, WorldFactsCompileContext world) {
        ArgumentNullException.ThrowIfNull(argument: call);
        ArgumentNullException.ThrowIfNull(argument: world);

        RuleException Malformed(string detail) => new(
            detail: $"'{name}' {detail}",
            refusal: WorldRuleRefusal.CurveMalformed,
            ruleName: ruleName
        );

        var length = (reading == WorldCurveReading.Length);
        var station = (reading == WorldCurveReading.Station);

        if (call.Count != (length ? 1 : (station ? 2 : 3))) {
            throw Malformed(detail: (length
                ? $"does not spell '{WorldRuleFacts.CurveLengthPrefix}<curve>'"
                : (station
                    ? $"does not spell '{WorldRuleFacts.CurveStationPrefix}<curve>:<point>' (curveStation(curve, point) in .puck)"
                    : $"does not spell '${call.Channel}:<curve>:x|y|z:<distance>' ({call.Channel}(curve, axis, distance) in .puck)")));
        }

        var curveName = call.Text(index: 0);

        if (WorldDefinitionRows.FindCurve(curves: world.Definition.Curves, name: curveName) is not { } row) {
            throw Malformed(detail: $"names no declared curves row '{curveName}'");
        }

        CompiledCurvatureSpline curve;

        try {
            curve = row.Compiled;
        } catch (CurvatureSplineException exception) {
            throw Malformed(detail: $"names the curves row '{curveName}', which does not compile — {exception.Message}");
        }

        if (length) {
            return new WorldCurveOperand(axis: 0, curve: curve, distance: null, reading: reading);
        }
        if (station) {
            if (!int.TryParse(s: call.Text(index: 1), style: System.Globalization.NumberStyles.None, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var point) || (point > curve.SegmentCount)) {
                throw Malformed(detail: $"reads point '{call.Text(index: 1)}'; the point is a whole number from 0 to {curve.SegmentCount}, the curve's last");
            }

            return new WorldCurveOperand(axis: point, curve: curve, distance: null, reading: reading);
        }

        var axis = call.Text(index: 1) switch {
            "x" => 0,
            "y" => 1,
            "z" => 2,
            _ => throw Malformed(detail: $"reads axis '{call.Text(index: 1)}'; the axis is x, y or z"),
        };
        var distanceText = call.Text(index: 2);

        if (!ExpressionSpelling.TryParse(
            error: out var error,
            program: out var parsed,
            text: distanceText
        )) {
            throw Malformed(detail: $"distance '{distanceText}' is not an expression: {error}");
        }

        var program = RuleCompiler.CompileExpression(
            context: world,
            expression: parsed,
            kind: CellKind.Fixed,
            ruleName: ruleName,
            verb: $"'{name}' distance"
        );

        RuleDataflow.CollectExpressionFacts(
            into: world.Needs,
            tokens: program
        );

        return new WorldCurveOperand(axis: axis, curve: curve, distance: (CompiledProgram)program, reading: reading);
    }
    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => CompiledCellRef.CollectReference(
        into: into,
        reference: DistanceFrom
    );
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => m_cost;
    /// <inheritdoc/>
    public override Fact Read(ref EvaluationFrame frame, scoped ReadOnlySpan<ResolvedKey> keys) {
        if (Reading == WorldCurveReading.Length) {
            return Fact.Finite(value: Curve.TotalLength);
        }
        if (Reading == WorldCurveReading.Station) {
            return Fact.Finite(value: m_station);
        }
        // A distance program that read an absence names no distance, and the read is absent too.
        if (!keys[0].Named) {
            return Fact.Absent(kind: CellKind.Fixed);
        }

        var sample = Curve.Evaluate(arcLength: FixedQ4816.FromRawBits(value: keys[0].Index));
        var vector = ((Reading == WorldCurveReading.Point) ? sample.Position : sample.Tangent);

        return Fact.Finite(value: Axis switch {
            0 => vector.X,
            1 => vector.Y,
            _ => vector.Z,
        });
    }
}
