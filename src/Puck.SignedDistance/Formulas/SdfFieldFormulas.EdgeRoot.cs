using static Puck.SignedDistance.SdfFormula;
using Condition = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfCondition>;
using Scalar = Puck.SignedDistance.SdfValue<Puck.SignedDistance.SdfScalar>;

namespace Puck.SignedDistance;

// === The edge root ================================================================================================
// The search that places a sign-changing lattice edge's crossing, written once and lowered to the host's reader (the
// struct Baking/SdfEdgeRoot completes) and the bake kernel's (isa/sdf-edge-root.hlsli, which the gradient kernel's
// surface rows run, passes/sdf-mesh-bake-stage.hlsli). Each reader drives it the same way, one row at a time: Start it
// from the edge's two end values, then, until Settled, probe the field's value and gradient Probe's distance along the
// edge from its start and hand the value and the gradient's component along the edge to Take, keeping the gradient of
// every probe Take returns true for. The row's answer is then Value, the kept gradient, Position and Flags. The drivers
// do no arithmetic of their own beyond adding Probe's distance to the start's component along the edge, so both
// readers probe the same points and take the same slopes.
//
// The search is a safeguarded Newton iteration over dual probes: each probe walks the field once in forward mode and
// answers its value and gradient together, so the slope along the edge comes with the value. A round measures one trial
// at Newton's estimate (the linear estimate first), and the search ends at a trial's Newton landing once that landing's
// error is under Converged: its step itself, or, for a step under Asymptotic, the error two trials whose values and
// slopes agree on one quadratic give it (the curvature their slopes measure, and the mismatch between their slopes and
// their values), or, for the first trial of a bracket whose ends were both measured, the error the curvatures each end's
// value gives the trial's quadratic (the larger, and their difference across the bracket as a first-order term, so a
// crease between the trial and an end is never taken as converged). Every trial stays inside the bracket the edge's end
// signs and the trials' signs keep, and a Newton
// estimate is followed only while it stays inside the bracket with the slope the bracket's ends give; otherwise the
// round bisects. A bracket whose remaining thirdings fill its remaining rounds is cut in thirds by two trials a round, so
// no search takes more than MostRounds rounds, and one cut to Tolerance ends at its middle (or at a Newton landing
// inside it). A bracket with one interpolated end (a transition ring's coarse corner, whose sign need not be the
// field's) ends at that end as soon as its measured end's value, times the field's step scale (the reciprocal of its
// Lipschitz bound, Reach), proves the field cannot reach zero across the bracket: the bound, not the rounds, closes it.
//
// Invariant: a search's Position lies inside its final bracket, whose ends differ in sign, and is either within Tolerance
// of every point of a bracket at most Tolerance wide, or a Newton landing from a measured trial whose estimated error is
// under Converged, or the interpolated end of a bracket the Lipschitz bound proves holds no root. Enforced here alone: Take is the one door a probe's answer passes, and its finishing steps the only
// ones that set Position. Where it stops: the landing's error is estimated from curvature measured over the trials'
// spacing, so a field that turns sharply between the trial and its landing (a kink inside the last step) can leave the
// root farther than the estimate, still inside the bracket.
//
// The trial whose Newton step is least is the one nearest the root by the field's own measure, and its gradient is the
// crossing's where it lies within Asymptotic of Position (measured): its value is carried along the edge to Position by
// that trial's slope, and the row is settled. Over that distance an accepted landing's curvature turns the slope along
// the edge by under Converged over Asymptotic of itself. Any other search (an end reading an exact zero, a root no trial
// lies near) takes one final probe at Position, whose value and gradient are the crossing's. A row whose ends both read
// zero is not searched at all: its one probe is at its start, which is how the host asks a plain sample's value and
// gradient through the same rows.
//
// Positions and steps are shares of the edge; a slope is the field's change along the whole edge (its gradient along the
// edge's axis times the edge's length). "None" is Huge for a step or error and Unset for a trial's position, so no field
// of the state is ever infinite or NaN.
internal static partial class SdfFieldFormulas {
    internal static readonly SdfFormulaMachine EdgeRoot = EdgeRootMachine();

    private static SdfFormulaMachine EdgeRootMachine() {
        const int MostRoundCount = 11;
        const double ToleranceShare = (1.0 / 8192.0);
        var machine = new SdfFormulaMachine(name: "SdfEdgeRoot", prefix: "sdfEdgeRoot", source: "SdfFieldFormulas.EdgeRoot",
            documentation: "One lattice edge's root search (SdfFieldFormulas.EdgeRoot): its bracket, its rounds' trials and the trial nearest its root.");

        var tolerance = machine.Real("Tolerance", "SDF_EDGE_ROOT_TOLERANCE", ToleranceShare, "The bracket width, as a share of the edge, at which a search ends.");
        var mostRounds = machine.Real("MostRounds", "SDF_EDGE_ROOT_MOST_ROUNDS", MostRoundCount, "The rounds a search takes at most: the nine thirdings that close an edge's bracket, and two before them.");
        var converged = machine.Real("Converged", "SDF_EDGE_ROOT_CONVERGED", (0.5 * ToleranceShare), "The error, as a share of the edge, under which a trial's Newton landing places its root.");
        var asymptotic = machine.Real("Asymptotic", "SDF_EDGE_ROOT_ASYMPTOTIC", (1.0 / 64.0),
            "The Newton step, as a share of the edge, under which a landing's error is estimated from the field's curvature, and the farthest a kept trial's gradient lies from the root it stands for.");
        var inset = machine.Real("Inset", "SDF_EDGE_ROOT_INSET", (0.125 * ToleranceShare), "How far inside the bracket's ends a trial stays, so a trial never repeats an end.");
        var quadratic = machine.Real("Quadratic", "SDF_EDGE_ROOT_QUADRATIC", 0.01,
            "How far, as a share of the steeper slope, two trials' secant may stray from the mean of their slopes while they are taken to measure one quadratic.");
        var huge = machine.Real("Huge", "SDF_EDGE_ROOT_HUGE", (1L << 46), "The step or error that stands for none: larger than any a finite answer yields that a search acts on.");
        var unset = machine.Real("Unset", "SDF_EDGE_ROOT_UNSET", -4.0, "Where a trial no search has read lies: off the edge, so no trial's position equals it.");

        var bracketedFlag = machine.Real("BracketedFlag", "SDF_EDGE_ROOT_BRACKETED_FLAG", 1.0, "The flag a settled row's Flags carries where both ends of its final bracket were measured, so the field changes sign in it.");
        var measuredFlag = machine.Real("MeasuredFlag", "SDF_EDGE_ROOT_MEASURED_FLAG", 2.0, "The flag a settled row's Flags carries where a trial's gradient stands for its crossing's, rather than a final probe's.");

        // The surface rows' layout, which the host writes and both drivers read: an edge row's fourth word is a whole
        // number, the edge's axis plus a code for each measured end; a row's answer is its value, then these words.
        machine.Count("MostProbes", "SDF_EDGE_ROOT_MOST_PROBES", ((2u * MostRoundCount) + 1u), "The probes a row takes at most: two a round, and a final probe at its root.");
        machine.Count("AxisMask", "SDF_EDGE_ROOT_AXIS_MASK", 3u, "The bits of an edge row's code that name its axis: zero x, one y, two z.");
        machine.Count("StartMeasuredCode", "SDF_EDGE_ROOT_START_MEASURED", 4u, "The code an edge row adds where its start's value was measured.");
        machine.Count("EndMeasuredCode", "SDF_EDGE_ROOT_END_MEASURED", 8u, "The code an edge row adds where its end's value was measured.");
        machine.Count("AnswerWords", "SDF_EDGE_ROOT_ANSWER_WORDS", 5u, "The words of a row's answer past its value: the gradient's three components, the root's position along the edge and the row's flags.");
        machine.Count("GroupRows", "SDF_EDGE_ROOT_GROUP_ROWS", 256u,
            "The rows one workgroup of the bake's surface kernel searches: its 64 threads each start on one and take the next as their searches settle, so a long search holds one thread rather than its wave.");
        machine.Count("WalkUnit", "SDF_EDGE_ROOT_WALK_UNIT", 4u,
            "What a searched row's answered flags word adds for each walk of the field its probes took (one a probe, five a probe whose walk kept no derivatives and took the four taps), above Flags' bits: the readers' count of the search's field work.");

        var low = machine.Field<SdfScalar>("Low", "The bracket's low end, as a share of the edge.");
        var high = machine.Field<SdfScalar>("High", "The bracket's high end, as a share of the edge.");
        var lowValue = machine.Field<SdfScalar>("LowValue", "The value the bracket's low end reads.");
        var highValue = machine.Field<SdfScalar>("HighValue", "The value the bracket's high end reads.");
        var lowMeasured = machine.Field<SdfCondition>("LowMeasured", "Whether the low end's value was measured (a measured sample's, or a trial's), not interpolated.");
        var highMeasured = machine.Field<SdfCondition>("HighMeasured", "Whether the high end's value was measured.");
        var first = machine.Field<SdfScalar>("First", "The round's trial, or its nearer one in a round of thirds.");
        var second = machine.Field<SdfScalar>("Second", "A round of thirds' farther trial.");
        var thirds = machine.Field<SdfCondition>("Thirds", "Whether the round cuts the bracket in thirds, with two trials.");
        var onSecond = machine.Field<SdfCondition>("OnSecond", "Whether the next probe is a round of thirds' second trial.");
        var firstValue = machine.Field<SdfScalar>("FirstValue", "A round of thirds' first trial's value, held until its second is answered.");
        var firstSlope = machine.Field<SdfScalar>("FirstSlope", "A round of thirds' first trial's slope.");
        var bestAt = machine.Field<SdfScalar>("BestAt", "Where the trial whose Newton step is least lies, Unset before any.");
        var bestStep = machine.Field<SdfScalar>("BestStep", "That trial's Newton step, Huge for one with none.");
        var bestSlope = machine.Field<SdfScalar>("BestSlope", "That trial's slope, zero for one not finite.");
        var bestValue = machine.Field<SdfScalar>("BestValue", "That trial's value.");
        var previousAt = machine.Field<SdfScalar>("PreviousAt", "The last trial before this round's whose slope runs the bracket's way, Unset before one.");
        var previousSlope = machine.Field<SdfScalar>("PreviousSlope", "That trial's slope.");
        var previousValue = machine.Field<SdfScalar>("PreviousValue", "That trial's value.");
        var rounds = machine.Field<SdfScalar>("Rounds", "The rounds closed, a whole number.");
        var done = machine.Field<SdfCondition>("Done", "Whether the search has placed its root.");
        var position = machine.Field<SdfScalar>("Position", "Where the root lies, as a share of the edge, once Done.");
        var final = machine.Field<SdfCondition>("Final", "Whether the next probe is the final one, at Position.");
        var settled = machine.Field<SdfCondition>("Settled", "Whether the row's answer is ready: Value, Position and the kept gradient.");
        var answer = machine.Field<SdfScalar>("Value", "The field's value at the root, once Settled.");
        var reach = machine.Field<SdfScalar>("Reach",
            "How far along the edge, as a share of it, a measured value proves the field keeps its sign, per field unit of its magnitude: the field's step scale (the reciprocal of its Lipschitz bound) over the edge's length; zero proves nothing.");

        var zero = Literal(0.0);
        var half = Literal(0.5);
        var yes = SdfFormulaMachine.Truth(value: true);

        // Whether a slope runs the way the bracket's ends change sign, so Newton's step from it heads into the bracket.
        Condition Agrees(Scalar slope) {
            var rising = (highValue > lowValue);

            return (Finite(slope) & (((slope > zero) & rising) | ((slope < zero) & !rising)));
        }

        {
            var start = machine.Procedure("Start",
                "Starts a row's search from its edge's end values, whether each was measured, the field's step scale (the reciprocal of its Lipschitz bound, zero for none known) and the edge's length; a row with an end reading zero, or whose measured end proves the field keeps its sign across the whole edge, is settled by one probe.");
            var startValue = start.ParameterOf<SdfScalar>("startValue");
            var endValue = start.ParameterOf<SdfScalar>("endValue");
            var startMeasured = start.ParameterOf<SdfCondition>("startMeasured");
            var endMeasured = start.ParameterOf<SdfCondition>("endMeasured");
            var stepScale = start.ParameterOf<SdfScalar>("stepScale");
            var startLength = start.ParameterOf<SdfScalar>("length");
            var startZero = start.Bind("startZero", Equal(startValue, zero));
            var ends = start.Bind("ends", (startZero | Equal(endValue, zero)));
            var linear = start.Bind("linearAt", (startValue / (startValue - endValue)));
            // An interpolated end's sign need not be the field's (a transition ring's coarse corners interpolate across a
            // layer thinner than their cell): where the measured end's value proves the field cannot reach zero within
            // the edge, the edge holds no root, and the search ends at the interpolated end at once rather than closing
            // its bracket on it round by round.
            var edgeReach = start.Bind("edgeReach", (stepScale / startLength));
            var proven = start.Bind("proven", Select((Finite(edgeReach) & (edgeReach > zero)), edgeReach, zero));
            var startClear = start.Bind("startClear", (startMeasured & !endMeasured & ((Abs(startValue) * proven) > Literal(1.0))));
            var endClear = start.Bind("endClear", (endMeasured & !startMeasured & ((Abs(endValue) * proven) > Literal(1.0))));
            var clear = start.Bind("clear", (!ends & (startClear | endClear)));

            start.Set(low, zero);
            start.Set(high, Literal(1.0));
            start.Set(lowValue, startValue);
            start.Set(highValue, endValue);
            start.Set(lowMeasured, startMeasured);
            start.Set(highMeasured, endMeasured);
            start.Set(first, Select(Finite(linear), Clamp(linear, (low + inset), (high - inset)), half));
            start.Set(second, zero);
            start.Set(thirds, SdfFormulaMachine.Truth(value: false));
            start.Set(onSecond, SdfFormulaMachine.Truth(value: false));
            start.Set(firstValue, zero);
            start.Set(firstSlope, zero);
            start.Set(bestAt, unset);
            start.Set(bestStep, huge);
            start.Set(bestSlope, zero);
            start.Set(bestValue, zero);
            start.Set(previousAt, unset);
            start.Set(previousSlope, zero);
            start.Set(previousValue, zero);
            start.Set(rounds, zero);
            // An end reading zero is the root, measured by the final probe; so is the interpolated end of an edge its
            // measured end proves clear.
            start.Set(done, (ends | clear));
            start.Set(final, (ends | clear));
            start.Set(settled, SdfFormulaMachine.Truth(value: false));
            start.Set(answer, zero);
            start.Set(position, Select(startZero, zero, Select(clear, Select(endClear, zero, Literal(1.0)), Literal(1.0))));
            start.Set(reach, proven);
        }
        {
            var probe = machine.Procedure<SdfScalar>("Probe", "Returns how far along the edge from its start the row's next probe lies, in the edge's own units.");
            var length = probe.ParameterOf<SdfScalar>("length");

            probe.Return((Select(final, position, Select(onSecond, second, first)) * length));
        }
        {
            var take = machine.Procedure<SdfCondition>("Take",
                "Takes the field's value and its gradient's component along the edge (per unit of the edge's length) at the probe Probe named; returns whether that probe's gradient is now the row's.");
            var value = take.ParameterOf<SdfScalar>("value");
            var gradient = take.ParameterOf<SdfScalar>("gradient");
            var length = take.ParameterOf<SdfScalar>("length");
            // The field's change along the whole edge, as the probe's gradient reads it.
            var slope = take.Bind("slope", (gradient * length));
            var finalProbe = take.Bind("finalProbe", final);
            var searching = take.Bind("searching", !finalProbe);

            take.Set(settled, yes, when: finalProbe);
            take.Set(answer, value, when: finalProbe);

            // The trial, Newton's step from it with the slope the bracket's ends give, and whether that step is the least
            // yet: a later trial with no step of its own replaces an earlier one with none, as the bracket only narrows
            // about the root.
            var at = take.Bind("at", Select(onSecond, second, first));
            var step = take.Bind("newtonStep", Select((Agrees(slope) & Finite(value)), Min(Abs((value / slope)), huge), huge));
            var best = take.Bind("best", (searching & !(step > bestStep)));

            take.Set(bestAt, at, when: best);
            take.Set(bestStep, step, when: best);
            take.Set(bestSlope, Select(Finite(slope), slope, zero), when: best);
            take.Set(bestValue, value, when: best);

            // A round of thirds holds its first trial until its second is answered; any other answer closes the round.
            var holding = take.Bind("holding", (searching & thirds & !onSecond));

            take.Set(firstValue, value, when: holding);
            take.Set(firstSlope, slope, when: holding);
            take.Set(onSecond, holding, when: searching);

            var closing = take.Bind("closing", (searching & !holding));

            take.Set(rounds, (rounds + Literal(1.0)), when: closing);

            var roundValue = take.Bind("roundValue", Select(thirds, firstValue, value));
            var roundSlope = take.Bind("roundSlope", Select(thirds, firstSlope, slope));
            // A trial reading an exact zero is the root.
            var firstZero = take.Bind("firstZero", (closing & Equal(roundValue, zero)));
            var secondZero = take.Bind("secondZero", (closing & !firstZero & thirds & Equal(value, zero)));

            take.Set(position, Clamp(first, low, high), when: firstZero);
            take.Set(position, Clamp(second, low, high), when: secondZero);

            var going = take.Bind("going", (closing & !firstZero & !secondZero));
            // The bracket as the round found it, before its trials narrow it: where both its ends were measured and no
            // earlier trial measured a slope, a lone trial's landing reads its error from the curvature the two ends give
            // it (Land).
            var bracketLow = take.Bind("bracketLow", low);
            var bracketHigh = take.Bind("bracketHigh", high);
            var bracketLowValue = take.Bind("bracketLowValue", lowValue);
            var bracketHighValue = take.Bind("bracketHighValue", highValue);
            var bracketMeasured = take.Bind("bracketMeasured", (lowMeasured & highMeasured & (previousAt < zero)));

            // Narrows the bracket by one trial: it takes the end whose sign it shares.
            void Narrow(string name, Scalar trial, Scalar trialValue, Condition when) {
                var inside = (when & (trial > low) & (trial < high));
                var below = ((trialValue < zero) & (lowValue < zero)) | (!(trialValue < zero) & !(lowValue < zero));
                var toLow = take.Bind("low" + name, (inside & below));
                var toHigh = take.Bind("high" + name, (inside & !below));

                take.Set(low, trial, when: toLow);
                take.Set(lowValue, trialValue, when: toLow);
                take.Set(lowMeasured, yes, when: toLow);
                take.Set(high, trial, when: toHigh);
                take.Set(highValue, trialValue, when: toHigh);
                take.Set(highMeasured, yes, when: toHigh);
            }

            Narrow("First", first, roundValue, going);
            Narrow("Second", second, value, (going & thirds));

            // Takes a trial's Newton landing where it lies inside the bracket and its error is the least so far: its step
            // under Converged; else, for a step under Asymptotic, the error the trial and the previous one give it where the
            // two measure one quadratic (the secant through their values matches the mean of their slopes to within
            // Quadratic of the steeper, as a quadratic's does exactly and a field that kinks between them does not): the
            // second-order term their change of slope gives, |f''| step² / (2 |f'|), and the first-order term the mismatch
            // itself gives, step |secant - mean| / |f'|, which is how far the measured slopes stray from what the values say
            // (a slope from taps rather than a dual walk reads a plane's slope a little off, and its landing lands that share
            // of the step off). Huge where the trials do not show the field to be smooth, so no landing is estimated from a
            // field they do not measure.
            (Scalar Landing, Scalar Error, Condition Landed) Land(string name, Scalar trial, Scalar trialValue, Scalar trialSlope, Condition when,
                (Scalar Landing, Scalar Error, Condition Landed)? prior) {
                var target = take.Bind("target" + name, (trial - (trialValue / trialSlope)));
                var landingStep = take.Bind("landingStep" + name, Abs((target - trial)));
                var span = (trial - previousAt);
                var mismatch = take.Bind("mismatch" + name, Abs((((trialValue - previousValue) / span) - (half * (trialSlope + previousSlope)))));
                var smooth = ((previousAt >= zero) & !Equal(previousAt, trial) & (mismatch <= (quadratic * Max(Abs(trialSlope), Abs(previousSlope)))));
                var curvature = Abs(((trialSlope - previousSlope) / span));
                var estimated = Select(smooth, Min((((half * curvature * landingStep) + mismatch) * (landingStep / Abs(trialSlope))), huge), huge);

                if (prior is null) {
                    // A first trial with no earlier slope beside it reads the field's curvature from the bracket's two
                    // measured ends instead: the second derivative of the quadratic through the trial's value and slope and
                    // each end's value. The larger of the two is the second-order term; their difference, over the farther
                    // end's distance, is first order, as a kink between the trial and an end shows (a field linear on the
                    // trial's side reads no curvature from that end and all of the kink's from the other), so a landing
                    // across a crease is never taken as converged on this estimate.
                    var lowSpan = take.Bind("lowSpan" + name, (bracketLow - trial));
                    var highSpan = take.Bind("highSpan" + name, (bracketHigh - trial));
                    var lowCurvature = take.Bind("lowCurvature" + name, ((Literal(2.0) * ((bracketLowValue - trialValue) - (trialSlope * lowSpan))) / (lowSpan * lowSpan)));
                    var highCurvature = take.Bind("highCurvature" + name, ((Literal(2.0) * ((bracketHighValue - trialValue) - (trialSlope * highSpan))) / (highSpan * highSpan)));
                    var ends = (half * ((Max(Abs(lowCurvature), Abs(highCurvature)) * landingStep) + (Abs((lowCurvature - highCurvature)) * Max(Abs(lowSpan), Abs(highSpan)))));
                    var endsKnown = (bracketMeasured & Finite(lowCurvature) & Finite(highCurvature));

                    estimated = Select(smooth, estimated, Select(endsKnown, Min((ends * (landingStep / Abs(trialSlope))), huge), huge));
                }
                var error = take.Bind("error" + name, Select((landingStep <= converged), landingStep, Select((landingStep <= asymptotic), estimated, huge)));
                var lands = (when & Agrees(trialSlope) & (target >= low) & (target <= high));

                if (prior is not { } earlier) {
                    var landed = take.Bind("landed" + name, lands);

                    return (target, take.Bind("landingError" + name, Select(landed, error, huge)), landed);
                }

                var nearer = take.Bind("lands" + name, (lands & (!earlier.Landed | (error < earlier.Error) | (Equal(error, earlier.Error) & (landingStep < Abs((earlier.Landing - trial)))))));

                return (
                    take.Bind("landing" + name, Select(nearer, target, earlier.Landing)),
                    take.Bind("landingError" + name, Select(nearer, error, earlier.Error)),
                    take.Bind("landed" + name, (earlier.Landed | nearer))
                );
            }
            // Keeps a trial whose slope runs the bracket's way as the previous one the next landing's error reads.
            void Remember(string name, Scalar trial, Scalar trialValue, Scalar trialSlope, Condition when) {
                var remembered = take.Bind("remembered" + name, (when & Agrees(trialSlope)));

                take.Set(previousAt, trial, when: remembered);
                take.Set(previousSlope, trialSlope, when: remembered);
                take.Set(previousValue, trialValue, when: remembered);
            }

            var landedFirst = Land("First", first, roundValue, roundSlope, going, prior: null);

            Remember("First", first, roundValue, roundSlope, going);

            var (landing, landingError, landed) = Land("Second", second, value, slope, (going & thirds), prior: landedFirst);

            Remember("Second", second, value, slope, (going & thirds));

            var width = take.Bind("width", (high - low));
            var middle = take.Bind("middle", ((low + high) * half));
            var ending = take.Bind("ending", (going & ((width <= tolerance) | (rounds >= mostRounds))));
            var converging = take.Bind("converging", (going & !ending & (landingError <= converged)));

            // A bracket with one interpolated end whose measured end proves the field keeps its sign up to it holds no root
            // (Start): the search ends at the interpolated end, as closing the bracket on it would.
            var clearToHigh = take.Bind("clearToHigh", (lowMeasured & !highMeasured & ((Abs(lowValue) * reach) > width)));
            var clearToLow = take.Bind("clearToLow", (highMeasured & !lowMeasured & ((Abs(highValue) * reach) > width)));
            var clearing = take.Bind("clearing", (going & !ending & !converging & (clearToHigh | clearToLow)));

            take.Set(position, Clamp(Select(landed, landing, middle), low, high), when: ending);
            take.Set(position, Clamp(landing, low, high), when: converging);
            take.Set(position, Select(clearToHigh, high, low), when: clearing);
            take.Set(done, yes, when: (firstZero | secondZero | ending | converging | clearing));

            // The thirdings the bracket still needs, ceil(log3(width / Tolerance)), fill the rounds left once the width
            // passes Tolerance times three to the rounds left less one: then every round cuts the bracket in thirds. The
            // thresholds are exact singles, so both readers decide alike.
            var continuing = take.Bind("continuing", (going & !ending & !converging & !clearing));
            var thirdsWidth = Literal(ToleranceShare);

            for (var closed = (MostRoundCount - 2); (closed >= 1); closed--) {
                thirdsWidth = Select(Equal(rounds, Literal(closed)), Literal((ToleranceShare * Math.Pow(3.0, ((MostRoundCount - 1) - closed)))), thirdsWidth);
            }

            var cutsThirds = take.Bind("cutsThirds", (width > thirdsWidth));

            take.Set(thirds, cutsThirds, when: continuing);
            take.Set(first, Select(cutsThirds, (low + (width * Literal((1.0 / 3.0)))), Select(landed, Clamp(landing, (low + inset), (high - inset)), middle)), when: continuing);
            take.Set(second, (low + (width * Literal((2.0 / 3.0)))), when: (continuing & cutsThirds));

            // A search that placed its root settles on its nearest trial where that lies near the root, its value carried
            // along the edge by the trial's slope; any other takes a final probe at the root.
            var settling = take.Bind("settling", (searching & done));
            var measured = take.Bind("measured", (Abs((position - bestAt)) <= asymptotic));

            take.Set(final, !measured, when: settling);
            take.Set(settled, measured, when: settling);
            take.Set(answer, (bestValue + (bestSlope * (position - bestAt))), when: (settling & measured));
            take.Return((finalProbe | best));
        }
        {
            var flags = machine.Procedure<SdfScalar>("Flags", "Returns a settled row's flags, a whole number: the sum of BracketedFlag and MeasuredFlag where each holds.");

            flags.Return((Select((lowMeasured & highMeasured), bracketedFlag, zero) + Select(final, zero, measuredFlag)));
        }

        return machine;
    }

    private static Condition Finite(Scalar value) => Condition.Of(SdfFormulaOp.Finite, value);
}
