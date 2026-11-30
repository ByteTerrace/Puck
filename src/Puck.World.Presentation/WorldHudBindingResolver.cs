using System.Globalization;
using Puck.Maths;
using Puck.Overlays;
using Puck.World.Client;
using Puck.Abstractions.Presentation;

namespace Puck.World;

/// <summary>
/// The render-side implementation of <see cref="IHudBindingResolver"/> for the closed <see cref="HudBindingVocabulary"/>:
/// resolves each frame's live value for <c>world.tick</c>, <c>world.fps</c>, <c>seat.&lt;n&gt;.position.{x,y,z}</c>,
/// <c>population.active</c>, <c>history.cursor</c>, <c>history.window</c>, and
/// <c>state.&lt;row&gt;[.&lt;key&gt;][.$target]</c>. Each token is parsed once, on first
/// sight. A state token on a world-scope panel reads the client's own <see cref="WorldStateMirror"/>; one on a seat's
/// player-scope panel reads the mirror of the world that seat is routed to (<see cref="WorldSeatBindings.GetRoutedState"/>),
/// where the seat registered its panel's reads, so a crossed seat's panel shows the world it is in. Either slot is found
/// afresh each frame, so it never reads a slot a document swap retired. Presentation-only:
/// every normalization here is cosmetic (which fraction of a gauge fills), never simulation state, and is free to
/// change without a determinism concern.
/// </summary>
/// <param name="client">The client whose mirror world-scope panels read, and whose tick <c>world.tick</c> presents.</param>
/// <param name="frameRate">The frame-rate monitor <c>world.fps</c> presents.</param>
/// <param name="feed">The published values whose body counts <c>population.active</c> presents and whose history window
/// the <c>history.*</c> tokens present; a window the boot world does not hold reads "off".</param>
/// <param name="continuum">The continuum a seat position resolves through.</param>
/// <param name="seatBindings">The seat bindings, whose routed mirror a seat's panel reads.</param>
/// <param name="readings">The host's optional named presentation sources.</param>
public sealed class WorldHudBindingResolver(WorldClient client, FrameRateMonitor frameRate, WorldPresentationFeed feed, WorldContinuum continuum, WorldSeatBindings seatBindings, PresentationReadings? readings = null) : IHudBindingResolver {
    private readonly char[] m_readingText = new char[64];

    /// <inheritdoc/>
    public PresentationReading ReadReading(string binding, int seat) {
        var (known, parsed) = Token(binding);
        return known && parsed.Kind is HudBindingKind.Reading or HudBindingKind.Recent ? readings?.Read(parsed.ReadingName!) ?? default : default;
    }

    /// <inheritdoc/>
    public int CopyRecent(string binding, int seat, Span<PresentationReading> destination) {
        var (known, parsed) = Token(binding);
        return known && parsed.Kind == HudBindingKind.Recent ? readings?.CopyRecent(parsed.ReadingName!, destination) ?? 0 : 0;
    }

    private void ResolveReading(string binding, int seat, out float fraction, out ReadOnlySpan<char> text) {
        var reading = ReadReading(binding, seat);
        fraction = reading.State == PresentationReadingState.Present && double.IsFinite(reading.Value) ? (float)Math.Clamp(reading.Value, 0, 1) : 0;
        if (reading.State != PresentationReadingState.Present) {
            text = reading.State == PresentationReadingState.Absent ? "absent" : "unmeasured";
        } else if (reading.Text is { } label) {
            text = label;
        } else {
            if (!reading.Value.TryFormat(m_readingText, out var length, "0.###", CultureInfo.InvariantCulture)) {
                _ = reading.Value.TryFormat(m_readingText, out length, "G6", CultureInfo.InvariantCulture);
            }
            text = m_readingText.AsSpan(0, length);
        }
    }
    // A generous FPS ceiling a gauge fraction normalizes against (240 covers every target hertz World boots at).
    private const float FpsNormalizerCeiling = 240f;
    // A generous symmetric world-extent a seat-position gauge fraction normalizes against — cosmetic only; a body
    // outside this range simply clamps to a full/empty gauge rather than under/overflowing.
    private const float PositionNormalizerHalfRange = 50f;
    // world.tick has no natural ceiling (it grows for the life of the session), so its gauge fraction cycles at this
    // period instead of saturating at 1 forever after the first few seconds — a visibly moving fill, which is the
    // point of binding a gauge to it at all.
    private const ulong TickCycleLength = 256UL;

    private readonly WorldClient m_client = client;
    private readonly FrameRateMonitor m_frameRate = frameRate;
    private readonly WorldPresentationFeed m_feed = feed;
    private readonly WorldContinuum m_continuum = continuum;
    private readonly WorldSeatBindings m_seatBindings = seatBindings;
    // Two UInt64 decimal values and their two-character separator, reused by the history bindings.
    private readonly char[] m_historyText = new char[42];
    // Every token seen so far, parsed once; an unknown token is remembered as unresolvable.
    private readonly Dictionary<string, (bool Known, HudBinding Binding)> m_tokens = new(comparer: StringComparer.Ordinal);

    private void ResolveFps(out float fraction, out ReadOnlySpan<char> text) {
        var fps = m_frameRate.Summarize().AverageFps;

        fraction = Math.Clamp(
            max: 1f,
            min: 0f,
            value: (fps / FpsNormalizerCeiling)
        );
        _ = fps.TryFormat(
            destination: m_readingText,
            charsWritten: out var written,
            format: "F1",
            provider: CultureInfo.InvariantCulture
        );
        text = m_readingText.AsSpan(start: 0, length: written);
    }
    private void ResolvePopulationActive(out float fraction, out ReadOnlySpan<char> text) {
        var tick = m_feed.Tick;
        var active = tick.SimulatedBodies;

        fraction = Math.Clamp(
            value: (((float)active) / Math.Max(val1: 1, val2: tick.PeerCapacity)),
            min: 0f,
            max: 1f
        );
        _ = active.TryFormat(destination: m_readingText, charsWritten: out var written, provider: CultureInfo.InvariantCulture);
        text = m_readingText.AsSpan(start: 0, length: written);
    }
    // Seat n (1-based) resolves through the same authority claim and frame mapping as its camera.
    private void ResolveSeatPosition(HudBindingKind kind, int seatIndex, out float fraction, out ReadOnlySpan<char> text) {
        var slot = (seatIndex - 1);

        if (!m_continuum.TryResolvePresentedSeatPose(
            interpolationAlpha: 1f,
            orientation: out _,
            position: out var position,
            slot: slot
        )) {
            fraction = 0f;
            text = "unavailable";

            return;
        }
        var component = kind switch {
            HudBindingKind.SeatPositionX => position.X,
            HudBindingKind.SeatPositionY => position.Y,
            _ => position.Z,
        };

        fraction = Math.Clamp(
            max: 1f,
            min: 0f,
            value: ((component + PositionNormalizerHalfRange) / (PositionNormalizerHalfRange * 2f))
        );
        _ = component.TryFormat(
            destination: m_readingText,
            charsWritten: out var written,
            format: "F2",
            provider: CultureInfo.InvariantCulture
        );
        text = m_readingText.AsSpan(start: 0, length: written);
    }
    // A state.<row> or state.<row>.<key> binding's value, read through the client's state mirror at the slot the token
    // registered. The plain token presents the eased follower of a cell carrying an easing trait, interpolated at the
    // frame's fraction; the .$target token presents the stored truth. The text shows the value the mirror read at
    // the delivered tick.
    //
    // The gauge fraction is computed from the row's own declared Min/Max envelope — cells share one envelope per row,
    // they do not carry their own — so a keyed row's gauge is exactly as meaningful as a slot's. A row/cell that does
    // not exist (validation refuses this at world scope, but a seat-scope panel can never verify existence, so the
    // render path stays honest too), a keyed row bound with the plain state.<row> form, or a row carrying no declared
    // range draws an empty gauge (fraction 0), the same "an unbound gauge draws empty" precedent every other gauge
    // follows; a bool/text row carries no range at all, so its gauge fraction is always 0.
    private void ResolveState(WorldStateMirror mirror, int slot, out float fraction, out ReadOnlySpan<char> text) {
        fraction = 0f;
        text = string.Empty;

        var sample = mirror.Sample(slot: slot);
        var value = sample.Value;

        if (!value.HasValue) {
            return;
        }

        text = FormatValueSpan(value: value, scratch: m_readingText);
        if (value.Kind is CellKind.Int or CellKind.Fixed && mirror.TryValue(slot, out var presented)) {
            fraction = Fraction(presented, sample.Min, sample.Max, value.Kind == CellKind.Fixed);
        }
    }
    private static ReadOnlySpan<char> FormatValueSpan(CellValue value, Span<char> scratch) {
        if (!value.HasValue) {
            return string.Empty;
        }

        switch (value.Kind) {
            case CellKind.Int: {
                _ = value.AsInt.TryFormat(destination: scratch, charsWritten: out var written, provider: CultureInfo.InvariantCulture);
                return scratch[..written];
            }
            case CellKind.Fixed: {
                if (FixedQ4816.FromRawBits(value: value.AsFixed).TryFormat(destination: scratch, charsWritten: out var written, format: default, provider: CultureInfo.InvariantCulture)) {
                    return scratch[..written];
                }
                return FixedQ4816.FromRawBits(value: value.AsFixed).ToString();
            }
            case CellKind.Bool:
                return (value.AsBool ? "true" : "false");
            case CellKind.Text:
                return (value.AsText ?? string.Empty);
            case CellKind.Vector: {
                const string Prefix = "vector[";
                Prefix.CopyTo(destination: scratch);
                _ = value.AsVector.Length.TryFormat(destination: scratch[Prefix.Length..], charsWritten: out var written, provider: CultureInfo.InvariantCulture);
                scratch[(Prefix.Length + written)] = ']';
                return scratch[..(Prefix.Length + written + 1)];
            }
            default:
                throw new ArgumentOutOfRangeException(paramName: nameof(value));
        }
    }
    /// <summary>Formats a state cell's value as a HUD binding shows it.</summary>
    /// <param name="value">The cell's value.</param>
    /// <returns>The text, empty for a cell holding no value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="value"/> is of a kind no binding presents.</exception>
    public static string FormatValue(CellValue value) => !value.HasValue ? string.Empty : value.Kind switch {
        CellKind.Int => value.AsInt.ToString(CultureInfo.InvariantCulture),
        CellKind.Fixed => FixedQ4816.FromRawBits(value.AsFixed).ToString(),
        CellKind.Bool => value.AsBool ? "true" : "false",
        CellKind.Text => value.AsText ?? string.Empty,
        CellKind.Vector => $"vector[{value.AsVector.Length.ToString(CultureInfo.InvariantCulture)}]",
        _ => throw new ArgumentOutOfRangeException(nameof(value))
    };
    /// <summary>Returns the fraction of its row's declared range a presented value fills, for a gauge: zero for a row
    /// declaring no range. The range is raw, so a fixed-point row's bounds convert to the presented value's units first.</summary>
    /// <param name="presented">The presented value.</param>
    /// <param name="min">The row's raw minimum, or <see langword="null"/> for none.</param>
    /// <param name="max">The row's raw maximum, or <see langword="null"/> for none.</param>
    /// <param name="fixedPoint">Whether the row holds Q48.16 fixed-point values.</param>
    /// <returns>The fraction, clamped to [0, 1].</returns>
    public static float Fraction(double presented, long? min, long? max, bool fixedPoint) {
        if (
            (min is not { } lo) ||
            (max is not { } hi) ||
            (hi <= lo)
        ) {
            return 0f;
        }

        var low = (fixedPoint
            ? ((double)FixedQ4816.FromRawBits(value: lo))
            : lo
        );
        var high = (fixedPoint
            ? ((double)FixedQ4816.FromRawBits(value: hi))
            : hi
        );

        return ((float)Math.Clamp(
            max: 1d,
            min: 0d,
            value: ((presented - low) / (high - low))
        ));
    }
    // history.cursor: the tick the world sits at, and where it lies in the window; history.window: the window's ends,
    // and how far it has filled toward its length. Both read "off" with an empty gauge while no window is held. Neither
    // reads a byte count: the keyframes' bytes include rows a seat may not read.
    private void ResolveHistory(HudBindingKind kind, out float fraction, out ReadOnlySpan<char> text) {
        if (m_feed.Tick.History is not { } history) {
            fraction = 0f;
            text = "off";

            return;
        }

        var (oldest, head, cursor, windowTicks) = history;

        if (kind == HudBindingKind.HistoryCursor) {
            fraction = ((head > oldest)
                ? (((float)(cursor - oldest)) / (head - oldest))
                : 1f);
            _ = cursor.TryFormat(destination: m_historyText, charsWritten: out var written, provider: CultureInfo.InvariantCulture);
            text = m_historyText.AsSpan(length: written, start: 0);

            return;
        }

        fraction = Math.Clamp(
            max: 1f,
            min: 0f,
            value: (((float)(head - oldest)) / Math.Max(
                val1: 1UL,
                val2: windowTicks
            ))
        );
        _ = oldest.TryFormat(destination: m_historyText, charsWritten: out var prefix, provider: CultureInfo.InvariantCulture);
        m_historyText[prefix] = '.';
        m_historyText[(prefix + 1)] = '.';
        _ = head.TryFormat(destination: m_historyText.AsSpan(start: (prefix + 2)), charsWritten: out var suffix, provider: CultureInfo.InvariantCulture);
        text = m_historyText.AsSpan(length: ((prefix + 2) + suffix), start: 0);
    }
    private void ResolveTick(out float fraction, out ReadOnlySpan<char> text) {
        var tick = m_client.Tick;

        fraction = (((float)(tick % TickCycleLength)) / TickCycleLength);
        _ = tick.TryFormat(destination: m_readingText, charsWritten: out var written, provider: CultureInfo.InvariantCulture);
        text = m_readingText.AsSpan(start: 0, length: written);
    }
    // The mirror a panel's state tokens read: the client's for a world-scope panel, and for a seat's panel the mirror of
    // the world the seat is routed to, or none before it is first routed.
    private WorldStateMirror? MirrorFor(int seat) {
        if (seat < 0) {
            return m_client.StateMirror;
        }

        m_seatBindings.GetRoutedState(
            definition: out _,
            slot: seat,
            state: out var routed
        );

        return routed;
    }
    private (bool Known, HudBinding Binding) Token(string binding) {
        if (m_tokens.TryGetValue(
            key: binding,
            value: out var seen
        )) {
            return seen;
        }

        var known = HudBindingVocabulary.TryParse(
            binding: out var parsed,
            token: binding
        );

        seen = (known, parsed);
        m_tokens[binding] = seen;

        return seen;
    }

    /// <inheritdoc/>
    public bool TryResolve(string binding, int seat, out float fraction, out ReadOnlySpan<char> text) {
        fraction = 0f;
        text = string.Empty;

        var (known, parsed) = Token(binding: binding);

        if (!known) {
            return false;
        }

        switch (parsed.Kind) {
            case HudBindingKind.Reading:
            case HudBindingKind.Recent:
                ResolveReading(binding, seat, out fraction, out text);
                return true;
            case HudBindingKind.WorldTick:
                ResolveTick(
                    fraction: out fraction,
                    text: out text
                );

                return true;
            case HudBindingKind.WorldFps:
                ResolveFps(
                    fraction: out fraction,
                    text: out text
                );

                return true;
            case HudBindingKind.HistoryCursor:
            case HudBindingKind.HistoryWindow:
                ResolveHistory(
                    fraction: out fraction,
                    kind: parsed.Kind,
                    text: out text
                );

                return true;
            case HudBindingKind.PopulationActive:
                ResolvePopulationActive(
                    fraction: out fraction,
                    text: out text
                );

                return true;
            case HudBindingKind.SeatPositionX:
            case HudBindingKind.SeatPositionY:
            case HudBindingKind.SeatPositionZ:
                ResolveSeatPosition(
                    kind: parsed.Kind,
                    seatIndex: parsed.SeatIndex,
                    fraction: out fraction,
                    text: out text
                );

                return true;
            case HudBindingKind.StateNamed:
                if (MirrorFor(seat: seat) is not { } mirror) {
                    return false;
                }

                var slot = mirror.SlotOf(
                    conversion: WorldStateConversion.Number,
                    token: binding
                );

                if (slot < 0) {
                    return false;
                }

                ResolveState(
                    fraction: out fraction,
                    mirror: mirror,
                    slot: slot,
                    text: out text
                );

                return true;
            default:
                return false;
        }
    }
}
