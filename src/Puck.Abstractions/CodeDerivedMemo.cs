using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Puck.Abstractions;

/// <summary>
/// A bounded memo of products of code held by a value key (a content key, a hash), the value-keyed peer of
/// <see cref="CodeDerivedTable{TKey, TValue}"/>: each key's value is derived once however many callers ask for it at once,
/// every value is forgotten once <see cref="CodeRevision.Current"/> moves, so a hot-reloaded process never serves a value
/// an earlier version of its code derived, and the memo drops every value when it reaches its bound, as an index rebuilt
/// from its readers' next asks. Safe for concurrent use.
/// </summary>
/// <typeparam name="TKey">The type of the keys.</typeparam>
/// <typeparam name="TValue">The type of the derived values.</typeparam>
/// <param name="bound">The most values held at once, at least one.</param>
public sealed class CodeDerivedMemo<TKey, [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicParameterlessConstructor)] TValue>(int bound) where TKey : notnull {
    private Generation m_generation = new(revision: CodeRevision.Current);

    // The values one code revision derived, each a lazy derivation so racing callers share one.
    private sealed class Generation(int revision) {
        public int Revision { get; } = revision;
        public ConcurrentDictionary<TKey, Lazy<TValue>> Values { get; } = new();
    }

    /// <summary>Gets the value derived from a key, deriving it when the memo holds none under the running code: once, the
    /// callers that ask meanwhile waiting for that one derivation.</summary>
    /// <typeparam name="TState">The type of what the derivation reads besides the key.</typeparam>
    /// <param name="key">The key.</param>
    /// <param name="state">What the derivation reads besides the key.</param>
    /// <param name="derive">The derivation.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="derive"/> is <see langword="null"/>.</exception>
    public TValue GetValue<TState>(TKey key, TState state, Func<TKey, TState, TValue> derive) {
        ArgumentNullException.ThrowIfNull(argument: derive);

        var values = Bounded().Values;

        return values.GetOrAdd(key: key, valueFactory: held => new Lazy<TValue>(valueFactory: () => derive(arg1: held, arg2: state))).Value;
    }
    /// <summary>Returns whether the memo holds a value for a key under the running code, deriving none.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when a value is held; a derivation still running counts as held and is waited
    /// for.</returns>
    public bool TryGetValue(TKey key, out TValue? value) {
        if (Current().Values.TryGetValue(key: key, value: out var held)) {
            value = held.Value;

            return true;
        }

        value = default;

        return false;
    }
    /// <summary>Holds a value for a key, in place of any value held for it.</summary>
    /// <param name="key">The key.</param>
    /// <param name="value">The value.</param>
    public void Set(TKey key, TValue value) => Bounded().Values[key] = new Lazy<TValue>(value: value);

    // The generation of the running code, a new one once the code has moved.
    private Generation Current() {
        var generation = Volatile.Read(location: ref m_generation);

        if (generation.Revision == CodeRevision.Current) {
            return generation;
        }

        var fresh = new Generation(revision: CodeRevision.Current);

        return ((Interlocked.CompareExchange(comparand: generation, location1: ref m_generation, value: fresh) == generation) ? fresh : Volatile.Read(location: ref m_generation));
    }
    // The generation of the running code, dropped for a new one when it holds the bound.
    private Generation Bounded() {
        var generation = Current();

        if (generation.Values.Count < Math.Max(val1: 1, val2: bound)) {
            return generation;
        }

        var fresh = new Generation(revision: generation.Revision);

        return ((Interlocked.CompareExchange(comparand: generation, location1: ref m_generation, value: fresh) == generation) ? fresh : Volatile.Read(location: ref m_generation));
    }
}
