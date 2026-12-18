using System.Diagnostics;

namespace Puck.Abstractions.Waiting;

/// <summary>Names the methods a thread is in, for a wait's report. It reads <see cref="DiagnosticMethodInfo"/>, which
/// answers in a trimmed and a native build too, and never the reflected method, whose metadata a trimmer may remove.</summary>
internal static class CallSites {
    /// <summary>Names the nearest methods on the calling thread's stack, innermost first, joined by <c> &lt; </c>.</summary>
    /// <param name="limit">The most methods to name.</param>
    /// <param name="skips">The frames left out, such as the waits' own.</param>
    /// <returns>The methods as <c>Type.Method</c>, or <c>unavailable</c> when the stack cannot be read: missing stack
    /// metadata must never interrupt a live wait.</returns>
    public static string Nearest(int limit, Func<DiagnosticMethodInfo, bool> skips) {
        try {
            var names = new List<string>(capacity: limit);

            foreach (var frame in new StackTrace(fNeedFileInfo: false).GetFrames()) {
                if ((DiagnosticMethodInfo.Create(frame: frame) is not { DeclaringTypeName: { Length: > 0 } type } method) || skips(arg: method)) { continue; }
                names.Add(item: $"{type[(type.LastIndexOfAny(anyOf: ['.', '+']) + 1)..]}.{method.Name}");
                if (names.Count == limit) { break; }
            }

            return string.Join(separator: " < ", values: names);
        } catch (Exception) {
            return "unavailable";
        }
    }
}
