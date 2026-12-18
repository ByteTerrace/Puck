using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace Puck.World.Transpiler.Lowering;

/// <summary>The first position of each row name in one array of named rows, answering what a scan of the array in
/// order answers, a miss as exactly as a hit, however the array or its rows changed since the last answer.</summary>
/// <param name="rows">The rows, each an object whose <c>name</c> member names it.</param>
/// <remarks><para>A lowering appends rows to the arrays it asks about, each named before it is appended, and clears an
/// array whose rows it moves elsewhere: the index reads only what was appended since it last answered. Any other change
/// is seen before an answer and the array is read again:</para>
/// <list type="bullet">
/// <item><description>a row removed, replaced, inserted or moved leaves some position the index read holding another
/// node than it read there;</description></item>
/// <item><description>a row renamed where it stands no longer parents the name node it was read by, since a node stands
/// under one parent at a time, nor does one whose name was removed;</description></item>
/// <item><description>a row read with no name is asked again whether it has one.</description></item>
/// </list>
/// <para>The checks compare references the index recorded, two a row, against one bulk copy of the array, so an answer
/// costs a few nanoseconds a row rather than the name read a scan makes of each.</para></remarks>
public sealed class WorldRowIndex(JsonArray rows) {
    private readonly Dictionary<string, int> m_first = new(comparer: StringComparer.Ordinal);
    // The nodes read, in order, and the node that named each when it was read (null for an object read with no name,
    // or an element that is no object).
    private readonly List<JsonNode?> m_read = [];
    private readonly List<JsonNode?> m_names = [];
    // The positions of the objects read with no name.
    private readonly List<int> m_unnamed = [];

    /// <summary>Gets the rows this index reads.</summary>
    public JsonArray Rows { get; } = rows;

    /// <summary>Returns the first row named <paramref name="name"/>.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The row, or <see langword="null"/> when no row carries the name.</returns>
    public JsonObject? First(string name) {
        ArgumentNullException.ThrowIfNull(argument: name);

        var count = Rows.Count;
        var current = ArrayPool<JsonNode?>.Shared.Rent(minimumLength: count);

        try {
            ((ICollection<JsonNode?>)Rows).CopyTo(array: current, arrayIndex: 0);
            if (!Current(current: current.AsSpan(length: count, start: 0))) {
                m_first.Clear();
                m_read.Clear();
                m_names.Clear();
                m_unnamed.Clear();
            }
            for (var position = m_read.Count; (position < count); position++) {
                var node = current[position];
                var named = ((node is JsonObject row) ? row["name"] : null);

                if ((named is not null) && (named.ToString() is { } text)) {
                    _ = m_first.TryAdd(key: text, value: position);
                } else if (node is JsonObject) {
                    m_unnamed.Add(item: position);
                }
                m_read.Add(item: node);
                m_names.Add(item: named);
            }
        } finally {
            ArrayPool<JsonNode?>.Shared.Return(array: current, clearArray: true);
        }
        return (m_first.TryGetValue(key: name, value: out var found) ? (Rows[found] as JsonObject) : null);
    }

    // Whether the nodes read stand where they were read, each still named by the node it was read by, and the objects
    // read with no name still have none.
    private bool Current(ReadOnlySpan<JsonNode?> current) {
        var read = CollectionsMarshal.AsSpan(list: m_read);
        var names = CollectionsMarshal.AsSpan(list: m_names);

        if (current.Length < read.Length) { return false; }
        for (var position = 0; (position < read.Length); position++) {
            if (!ReferenceEquals(objA: current[position], objB: read[position])) { return false; }
            if ((names[position] is { } name) && !ReferenceEquals(objA: name.Parent, objB: read[position])) { return false; }
        }
        foreach (var position in CollectionsMarshal.AsSpan(list: m_unnamed)) {
            if (((JsonObject)read[position]!).ContainsKey(propertyName: "name")) { return false; }
        }
        return true;
    }
}
