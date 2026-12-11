using System.Diagnostics;
using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.Shaders;

namespace Puck.World.Client;

/// <summary>What moved a view's render grid on the latest frame (<see cref="WorldDynamicResolution.Signal"/>).</summary>
public enum WorldDynamicResolutionSignal {
    /// <summary>Dynamic resolution is off: the grid is the ceiling.</summary>
    Off,
    /// <summary>The GPU's own frame time: each newly read timed frame of the views against the display period.</summary>
    Gpu,
    /// <summary>The present timing, where the GPU's frame time is unavailable: each new present's interval against the
    /// display period.</summary>
    Present,
    /// <summary>No timing or display period is available: the grid holds.</summary>
    Unavailable,
    /// <summary>A pinned grid (<c>world.render-scale pin &lt;scale&gt;</c>), which no load moves.</summary>
    Pin,
}
/// <summary>The load the dynamic-resolution controller reads each frame, from the world's views: the GPU's time for their
/// renders timed since the last reading and the presenter's latest confirmed present. Each reading names the
/// grid its renders recorded their passes at. A host reports what it can read and nothing else.</summary>
public interface IWorldFrameLoadSource {
    /// <summary>Asks for the views' GPU frame time to be measured, or stops asking: timestamps cost a pool and a readback
    /// per frame in flight, so they are recorded only while a reader asks.</summary>
    /// <param name="required">Whether the controller reads the GPU's frame time.</param>
    void RequireGpuTiming(bool required);
    /// <summary>Asks for the views' render completions to be accounted for, or stops asking: while asked, a view that
    /// leaves the graph keeps its completed renders for <see cref="TakeCompletions"/>; once not, nothing is kept for a
    /// reader that no longer reads.</summary>
    /// <param name="required">Whether the controller reads the views' completions.</param>
    void RequireCompletions(bool required);
    /// <summary>Reads the GPU's time for the views' renders timed since the previous reading: each view's newest timed
    /// render not read before, its summed pass time in seconds, summed over the views.</summary>
    /// <param name="reading">The reading, which is not fresh when no view was timed since the previous one.</param>
    /// <returns><see langword="true"/> when the device times the views.</returns>
    bool TryReadGpuFrame(out WorldFrameLoadReading reading);

    /// <summary>Gets the latest confirmed present, or <see cref="PresentTimingSample.Unavailable"/>.</summary>
    PresentTimingSample LastPresentTiming { get; }

    /// <summary>Reads and clears every view's renders completed since the previous read, summarized over all of them
    /// (<see cref="ShaderPipelineCompletions.Then"/>): every render, not only each view's newest, so the summary names a
    /// grid only when every one of them recorded it.</summary>
    /// <returns>The completions since the previous read; none when the views' completions cannot be read.</returns>
    ShaderPipelineCompletions TakeCompletions();
}
/// <summary>
/// The one dynamic-resolution controller: each frame it chooses the render grid, a fraction of the output on each axis,
/// that every one of the presenter's own views renders at, between a floor and the render-scale ceiling. The grid moves
/// inside the allocation the ceiling sized, so no frame reallocates, rebuilds or resets history; the presenter carries
/// it as <c>SdfViewSnapshot.ResolvedRenderScale</c>, composed with a layout transition's dip. Presentation only: it
/// reads no simulation state and writes none.
/// <para>
/// It reads one load signal, and each fresh sample of it moves the grid through one response (<see cref="Respond"/>).
/// Where the display rate is known, the signal is the GPU's own frame time, the views' newly timed renders' pass time
/// against the display period; a present-paced display reads every kept present as exactly its period, so only the
/// GPU's time can show the headroom to raise the grid again. Where the device does not time the views, it is the
/// present timing, a new present's interval against the display period. Where neither timing or no display period
/// is available, the grid holds its last scale (the ceiling on first use). A pin overrides the load.
/// </para>
/// <para>
/// The views render the grid quantized (<see cref="GridOf"/>), so a sample is taken only at the grid the views are
/// rendering now: a reading whose renders recorded another grid, as a reading delayed past a grid move does, moves
/// nothing. A present names no frame, so a present interval is a sample only when the views' completed renders were
/// all at the current grid from the present that started it to the one that ends it, as their completion summaries
/// (<see cref="IWorldFrameLoadSource.TakeCompletions"/>) state. When the budget falls between two
/// adjacent grids the controller settles on the cheaper one: a sample over the budget marks its grid
/// (<see cref="OverGrid"/>), and a rise stops below the marked grid until a sample predicts the marked grid within the
/// budget, its share scaled by the two grids' area ratio, which clears the mark. The grids are dyadic, so that
/// prediction is compared exactly, inclusive at the budget.
/// </para>
/// </summary>
public sealed class WorldDynamicResolution {
    /// <summary>The relative distance from the budget inside which a sample leaves the grid where it is.</summary>
    public const double Deadband = 0.1;
    /// <summary>The largest share of the grid one sample lowers it by.</summary>
    public const double MaximumFall = (1d / 16d);
    /// <summary>The largest share of the grid one sample raises it by.</summary>
    public const double MaximumRise = (1d / 32d);
    /// <summary>The share of the display's period a held view leaves free (<see cref="BudgetOf"/>): room for the least
    /// background GPU work a frame admits and for the frame-to-frame spread of the pass times.</summary>
    public const double Headroom = (1d / 16d);
    /// <summary>The least share of the display's period a view's budget is (<see cref="BudgetOf"/>), however much the
    /// rest of the frame takes.</summary>
    public const double LeastBudgetShare = 0.25;
    /// <summary>The samples the mean of a view's own load follows (<see cref="MeanLoad"/>).</summary>
    public const int MeanSamples = 8;

    private double m_completedGrid;
    private double m_meanLoad;
    private uint m_lastPresentCount;
    private long m_lastPresentTicks;
    private double m_overGrid;
    private double m_presentGrid;
    private float m_scale;
    private bool m_wasPinned;

    /// <summary>Gets the scale the latest <see cref="Advance"/> chose, or zero before the first.</summary>
    public float Scale => m_scale;
    /// <summary>Gets the grid the views render the latest <see cref="Advance"/>'s scale at (<see cref="GridOf"/>), or zero
    /// before the first.</summary>
    public double Grid { get; private set; }
    /// <summary>Gets the lowest grid a sample measured over the budget, which no rise reaches until a sample predicts it
    /// within the budget, or zero for none.</summary>
    public double OverGrid => m_overGrid;
    /// <summary>Gets the mean of the view's own fresh GPU samples, in seconds, over about <see cref="MeanSamples"/> of
    /// them, or zero before the first: what the view's renders take of a frame, which a caller subtracts from the
    /// frame's whole GPU time to find what the rest of the frame takes (<see cref="BudgetOf"/>).</summary>
    public double MeanLoad => m_meanLoad;
    /// <summary>Gets what the latest <see cref="Advance"/> held the GPU's frame time of the views to, in seconds, or
    /// zero before a GPU sample was read.</summary>
    public double Budget { get; private set; }
    /// <summary>Gets what moved the grid on the latest <see cref="Advance"/>.</summary>
    public WorldDynamicResolutionSignal Signal { get; private set; }

    /// <summary>Returns what a view's renders are held to so the whole frame fits the display's period: the grid holds
    /// while the view's load is within <see cref="Deadband"/> of the answer, so the answer is set where the top of that
    /// band meets what the period leaves the view, the period less <see cref="Headroom"/> of it and less the GPU time
    /// the frame spends outside the view (the residencies' uploads, the shadows among them, and every other view's
    /// render).</summary>
    /// <param name="periodSeconds">The display's period, in seconds; positive.</param>
    /// <param name="outsideSeconds">The GPU time a frame spends outside the view's renders, in seconds.</param>
    /// <returns>The view's budget, in seconds: at least <see cref="LeastBudgetShare"/> of the period.</returns>
    public static double BudgetOf(double periodSeconds, double outsideSeconds) => Math.Max(
        val1: (periodSeconds * LeastBudgetShare),
        val2: (((periodSeconds * (1d - Headroom)) - Math.Max(val1: 0d, val2: outsideSeconds)) / (1d + Deadband))
    );

    /// <summary>Returns the grid the views render a scale at: the scale quantized as the render graph quantizes an
    /// extent (<see cref="RenderGraphExtent.Quantize(double)"/>), no larger than the quantized ceiling.</summary>
    /// <param name="scale">The scale, in (0, 1].</param>
    /// <param name="ceiling">The render-scale ceiling, in (0, 1].</param>
    /// <returns>The grid, as a fraction of the output on each axis.</returns>
    public static double GridOf(float scale, float ceiling) => Math.Min(
        val1: RenderGraphExtent.Quantize(fraction: scale),
        val2: RenderGraphExtent.Quantize(fraction: ceiling)
    );
    /// <summary>Moves a grid by one fresh load sample. Within <see cref="Deadband"/> of the budget, both bounds included,
    /// the grid holds; outside it the grid moves toward the scale whose area meets the budget, since the load scales with
    /// the grid's area, by at most <see cref="MaximumFall"/> or <see cref="MaximumRise"/> of itself, clamped between the
    /// floor and the ceiling. A sample of no load at all raises it by the most.</summary>
    /// <param name="scale">The grid the sample was taken at.</param>
    /// <param name="load">The sample: GPU frame time or a present interval.</param>
    /// <param name="budget">What the sample is held to, in the load's unit.</param>
    /// <param name="floor">The lowest grid.</param>
    /// <param name="ceiling">The highest grid.</param>
    /// <returns>The next grid.</returns>
    public static float Respond(float scale, double load, double budget, float floor, float ceiling) {
        var low = Math.Min(val1: floor, val2: ceiling);
        var share = (load / budget);

        if (!double.IsFinite(d: share) || (share < 0d) || ((share >= (1d - Deadband)) && (share <= (1d + Deadband)))) {
            return Math.Clamp(max: ceiling, min: low, value: scale);
        }

        var next = Math.Clamp(
            max: (scale * (1d + MaximumRise)),
            min: (scale * (1d - MaximumFall)),
            value: (scale / Math.Sqrt(d: share))
        );

        return Math.Clamp(max: ceiling, min: low, value: ((float)next));
    }
    /// <summary>Forgets the grid, the pin and the over-budget mark, for a view whose policy is off and renders its ceiling:
    /// the next <see cref="Advance"/> starts from that ceiling, so a policy resumed after a pin or an off switch moves from
    /// the grid the view last rendered, by at most one step.</summary>
    public void Reset() {
        m_scale = 0f;
        m_wasPinned = false;
        m_meanLoad = 0d;
        Budget = 0d;
        m_overGrid = 0d;
        m_presentGrid = 0d;
        m_completedGrid = 0d;
        Grid = 0d;
        Signal = WorldDynamicResolutionSignal.Off;
    }
    /// <summary>Chooses this frame's render grid.</summary>
    /// <param name="load">The frame's load, or <see langword="null"/> for none, which holds the grid.</param>
    /// <param name="displayHertz">The display's presented frames a second, or zero when unknown.</param>
    /// <param name="ceiling">The render-scale ceiling, in (0, 1]: the grid never exceeds it.</param>
    /// <param name="floor">The lowest grid the load may move to; the ceiling when it is higher.</param>
    /// <param name="pin">A pin grid in (0, 1], which the load does not move, or zero for none.</param>
    /// <param name="budgetSeconds">What the GPU's frame time of the views is held to, in seconds (<see cref="BudgetOf"/>),
    /// or zero or less for the display's whole period. A present interval is always held to the period.</param>
    /// <returns>The scale, in (0, <paramref name="ceiling"/>], which the views render at its grid
    /// (<see cref="GridOf"/>).</returns>
    public float Advance(IWorldFrameLoadSource? load, int displayHertz, float ceiling, float floor, float pin, double budgetSeconds = 0d) {
        if (pin > 0f) {
            m_wasPinned = true;
            Signal = WorldDynamicResolutionSignal.Pin;
            m_overGrid = 0d;
            m_presentGrid = 0d;

            return Choose(ceiling: ceiling, scale: Math.Clamp(pin, Math.Min(val1: floor, val2: ceiling), ceiling));
        }

        var scale = ((m_scale > 0f) ? Math.Clamp(value: m_scale, min: Math.Min(val1: floor, val2: ceiling), max: ceiling) : ceiling);
        var previous = scale;
        var released = m_wasPinned;

        m_wasPinned = false;
        var present = (load?.LastPresentTiming ?? PresentTimingSample.Unavailable);

        if ((displayHertz > 0) && (load is not null) && load.TryReadGpuFrame(reading: out var frame)) {
            Signal = WorldDynamicResolutionSignal.Gpu;
            m_presentGrid = 0d;
            if (frame.IsFresh && double.IsFinite(d: frame.Load) && (frame.Load >= 0d)) {
                m_meanLoad = ((m_meanLoad > 0d) ? (m_meanLoad + ((frame.Load - m_meanLoad) * (2d / (MeanSamples + 1d)))) : frame.Load);
            }
            Budget = ((budgetSeconds > 0d) ? budgetSeconds : (1d / displayHertz));
            scale = Take(budget: Budget, ceiling: ceiling, floor: floor, reading: frame, scale: scale);
        } else if (present.IsAvailable && (displayHertz > 0)) {
            Signal = WorldDynamicResolutionSignal.Present;
            scale = AdvancePresent(ceiling: ceiling, displayHertz: displayHertz, floor: floor, load: load, present: present, scale: scale);
        } else {
            Signal = WorldDynamicResolutionSignal.Unavailable;
            m_presentGrid = 0d;
        }

        // Releasing a pin keeps the view's policy history. A resumed timing sample may not jump from the
        // pinned grid to its ceiling in that first automatic step.
        if (released) {
            scale = Math.Clamp(scale,
                Math.Max(val1: Math.Min(val1: floor, val2: ceiling), val2: ((float)(previous * (1d - MaximumFall)))),
                Math.Min(val1: ceiling, val2: ((float)(previous * (1d + MaximumRise)))));
        }
        return Choose(ceiling: ceiling, scale: scale);
    }

    private float Choose(float scale, float ceiling) {
        m_scale = scale;
        Grid = GridOf(ceiling: ceiling, scale: scale);

        return scale;
    }
    // A new present's interval, per present since the last, against the display period. The views' completed renders
    // name the grid: an interval is a sample only when every render completed from its start to its end was at the
    // current grid, and otherwise only restarts the clock.
    private float AdvancePresent(IWorldFrameLoadSource? load, PresentTimingSample present, int displayHertz, float ceiling, float floor, float scale) {
        if ((load?.TakeCompletions() is { Renders: > 0 } completed)) {
            m_completedGrid = completed.Grid;

            if (completed.Grid != m_presentGrid) {
                m_presentGrid = 0d;
            }
        }

        var count = present.PresentCount;

        if (count == m_lastPresentCount) {
            return scale;
        }

        var current = GridOf(ceiling: ceiling, scale: scale);
        var sampled = ((m_presentGrid != 0d) && (m_presentGrid == current));
        var presents = unchecked((count - m_lastPresentCount));
        var interval = (((double)(present.PresentTimestampTicks - m_lastPresentTicks)) / (presents * ((double)Stopwatch.Frequency)));

        m_lastPresentCount = count;
        m_lastPresentTicks = present.PresentTimestampTicks;
        m_presentGrid = ((m_completedGrid == current) ? current : 0d);

        return (sampled
            ? Take(budget: (1d / displayHertz), ceiling: ceiling, floor: floor, reading: new WorldFrameLoadReading(Grid: current, Load: interval, Renders: 1), scale: scale)
            : scale);
    }
    // One sample. Only a fresh reading at the grid the views render now is one; an over-budget sample marks its grid,
    // and a rise onto the marked grid stops at the current grid unless the sample, scaled by the grids' area ratio,
    // predicts the marked grid within the budget.
    private float Take(WorldFrameLoadReading reading, double budget, float ceiling, float floor, float scale) {
        var current = GridOf(ceiling: ceiling, scale: scale);

        if (!reading.IsFresh || (reading.Grid != current)) {
            return scale;
        }

        var share = (reading.Load / budget);
        var next = Respond(budget: budget, ceiling: ceiling, floor: floor, load: reading.Load, scale: scale);

        if (double.IsFinite(d: share) && (share > (1d + Deadband))) {
            m_overGrid = current;
        } else if ((next > scale) && (m_overGrid > 0d)) {
            // The grids are dyadic, so their areas are exact; the comparison of the products is exact too.
            if (ProductAtMost(a: reading.Load, b: (m_overGrid * m_overGrid), c: budget, d: (current * current))) {
                m_overGrid = 0d;
            } else if (GridOf(ceiling: ceiling, scale: next) >= m_overGrid) {
                next = Math.Max(val1: scale, val2: Math.Min(val1: ((float)current), val2: ceiling));
            }
        }

        return next;
    }
    // Whether a * b <= c * d exactly, for finite non-negative doubles: each product of two 53-bit significands is exact
    // in 106 bits, and the two are compared at their binary exponents without rounding.
    private static bool ProductAtMost(double a, double b, double c, double d) {
        var (left, leftExponent) = Product(x: a, y: b);
        var (right, rightExponent) = Product(x: c, y: d);

        if (left == UInt128.Zero) {
            return true;
        }
        if (right == UInt128.Zero) {
            return false;
        }

        // The product with the higher top bit is the larger; with equal top bits, align the exponents and compare.
        var leftTop = ((128 - ((int)UInt128.LeadingZeroCount(value: left))) + leftExponent);
        var rightTop = ((128 - ((int)UInt128.LeadingZeroCount(value: right))) + rightExponent);

        if (leftTop != rightTop) {
            return (leftTop < rightTop);
        }

        return ((leftExponent >= rightExponent)
            ? ((left << (leftExponent - rightExponent)) <= right)
            : (left <= (right << (rightExponent - leftExponent))));
    }
    // A product of two finite non-negative doubles as an exact significand and binary exponent.
    private static (UInt128 Significand, int Exponent) Product(double x, double y) {
        var (xs, xe) = Decompose(value: x);
        var (ys, ye) = Decompose(value: y);

        return ((((UInt128)xs) * ys), (xe + ye));
    }
    private static (ulong Significand, int Exponent) Decompose(double value) {
        var bits = BitConverter.DoubleToUInt64Bits(value: value);
        var exponent = ((int)((bits >> 52) & 0x7FFUL));
        var fraction = bits & 0xFFFFFFFFFFFFFUL;

        return ((exponent == 0)
            ? (fraction, -1074)
            : (fraction | (1UL << 52), (exponent - 1075)));
    }
}
