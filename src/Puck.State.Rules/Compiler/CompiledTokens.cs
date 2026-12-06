using System.Collections;

namespace Puck.State.Rules;

/// <summary>The postfix view of a compiled gate or expression. Analysis and read-back use this view, while
/// evaluation uses the closure tree kept by <see cref="CompiledProgram"/> or <see cref="CompiledGate"/>.</summary>
/// <typeparam name="TToken">The token type.</typeparam>
/// <remarks>The view is read-only. A caller that assembles transient tokens evaluates a span.</remarks>
public abstract class CompiledTokens<TToken> : IReadOnlyList<TToken> where TToken : struct {
    private readonly TToken[]? m_tokens;

    protected CompiledTokens() { }

    /// <summary>Initializes a new instance of the <see cref="CompiledTokens{TToken}"/> class.</summary>
    /// <param name="tokens">The postfix tokens.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tokens"/> is <see langword="null"/>.</exception>
    protected CompiledTokens(TToken[] tokens) {
        ArgumentNullException.ThrowIfNull(argument: tokens);

        m_tokens = tokens;
    }

    /// <summary>Gets how many tokens the sequence holds.</summary>
    public int Count => Tokens.Length;
    /// <summary>Gets how many tokens the sequence holds.</summary>
    public int Length => Count;
    /// <summary>Gets the postfix analysis view.</summary>
    public virtual TToken[] Tokens => m_tokens!;

    /// <summary>Gets one token.</summary>
    /// <param name="index">The token's position.</param>
    public TToken this[int index] => Tokens[index];

    /// <summary>Returns the tokens as a span.</summary>
    /// <returns>The span.</returns>
    public ReadOnlySpan<TToken> AsSpan() => Tokens;
    /// <summary>Returns a span over part of the tokens.</summary>
    /// <param name="start">The first token.</param>
    /// <param name="length">How many tokens.</param>
    /// <returns>The span.</returns>
    public ReadOnlySpan<TToken> AsSpan(int start, int length) => Tokens.AsSpan(start: start, length: length);
    /// <summary>Returns the span enumerator over the tokens, so a <see langword="foreach"/> reads them by reference.</summary>
    /// <returns>The enumerator.</returns>
    public ReadOnlySpan<TToken>.Enumerator GetEnumerator() => AsSpan().GetEnumerator();
    /// <summary>Copies the tokens.</summary>
    /// <returns>A new array.</returns>
    public TToken[] ToArray() => [.. Tokens];

    IEnumerator<TToken> IEnumerable<TToken>.GetEnumerator() => ((IEnumerable<TToken>)Tokens).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => Tokens.GetEnumerator();
}
