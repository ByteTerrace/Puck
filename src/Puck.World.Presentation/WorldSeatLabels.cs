using System.Collections.Concurrent;
using System.Text;
using Puck.World.Client;

namespace Puck.World;

/// <summary>Resolves the labels a seat's binding bar shows: literal text, or a template whose placeholders in braces
/// (<see cref="HudTemplate"/>'s grammar) each name a state cell, <c>{state.&lt;row&gt;.$body}</c> reading the cell of
/// the seat's own body in the world it is routed to (a page's label reads, say, what the seat holds). A seat's label is
/// composed again only when a cell it reads changed, so a frame that changes none reads the held text. Presentation
/// only; one thread reads it.</summary>
/// <param name="bindings">Each seat's routed world and body.</param>
public sealed class WorldSeatLabels(WorldSeatBindings bindings) {
    // A label's parse, held by its text: the runs, and each placeholder's binding.
    private sealed record Parsed(HudTemplateSegment[] Segments, StateBinding?[] Bindings);
    // What a seat's held label was composed from, and the text.
    private sealed class Held {
        public string? Label;
        public CellValue[] Values = [];
        public string Text = string.Empty;
    }

    private readonly WorldSeatBindings m_bindings = bindings ?? throw new ArgumentNullException(paramName: nameof(bindings));
    private readonly Held[] m_held = [.. Enumerable.Range(start: 0, count: PlayerRoster.MaxSlots).Select(selector: static _ => new Held())];
    private readonly ConcurrentDictionary<string, Parsed?> m_parsed = new(comparer: StringComparer.Ordinal);
    private readonly StringBuilder m_text = new();

    private static Parsed? Parse(string label) {
        if (!label.Contains(value: '{') || !HudTemplate.TryParse(error: out _, segments: out var segments, template: label)) {
            return null;
        }

        var bindings = new StateBinding?[segments.Count];

        for (var index = 0; (index < segments.Count); index++) {
            bindings[index] = ((segments[index].IsPlaceholder && StateBinding.TryParse(binding: out var binding, token: segments[index].Text)) ? binding : null);
        }
        return new Parsed(Bindings: bindings, Segments: [.. segments]);
    }

    /// <summary>Returns the text a seat shows for a label.</summary>
    /// <param name="slot">The seat, zero-based.</param>
    /// <param name="label">The authored label.</param>
    /// <returns>The label as it reads for the seat: the text itself when it holds no placeholder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="label"/> is <see langword="null"/>.</exception>
    public string Of(int slot, string label) {
        ArgumentNullException.ThrowIfNull(argument: label);

        if ((((uint)slot) >= ((uint)m_held.Length)) || (m_parsed.GetOrAdd(key: label, valueFactory: Parse) is not { } parsed)) {
            return label;
        }

        m_bindings.GetRoutedState(definition: out _, slot: slot, state: out var mirror);

        var held = m_held[slot];
        var body = m_bindings.RoutedEntityIndex(slot: slot);
        var same = (ReferenceEquals(objA: held.Label, objB: label) && (held.Values.Length == parsed.Segments.Length));

        if (!same) { held.Values = new CellValue[parsed.Segments.Length]; }
        for (var index = 0; (index < parsed.Segments.Length); index++) {
            var value = default(CellValue);

            if ((parsed.Bindings[index] is { } binding) && (mirror is not null) &&
                StateBinding.TryResolveBodyKey(bodyIndex: body, key: binding.Key, resolved: out var key) && mirror.TryRead(key: key, row: binding.Row, value: out var read)) {
                value = read;
            }
            same &= value.Equals(other: held.Values[index]);
            held.Values[index] = value;
        }
        if (same) {
            return held.Text;
        }

        _ = m_text.Clear();
        for (var index = 0; (index < parsed.Segments.Length); index++) {
            var segment = parsed.Segments[index];

            _ = (segment.IsPlaceholder ? m_text.Append(value: WorldHudBindingResolver.FormatValue(value: held.Values[index])) : m_text.Append(value: segment.Text));
        }

        held.Label = label;
        held.Text = m_text.ToString();
        return held.Text;
    }
}
