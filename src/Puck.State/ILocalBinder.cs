namespace Puck.State;

/// <summary>Computes a rule's judged local on its first read, for a host whose <see cref="IEffectHost.PendLocals"/>
/// took it: a gate that closes before it reads a local never computes that local, as a gate that short-circuits never
/// reads its later conjuncts.</summary>
public interface ILocalBinder {
    /// <summary>Computes the local at <paramref name="ordinal"/> into the host's slot for it, recording a refusal for
    /// the evaluation in flight to answer once its gate has decided.</summary>
    /// <param name="ordinal">The local's slot in the rule.</param>
    void Bind(int ordinal);
}
