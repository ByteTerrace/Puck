namespace Puck.Shaders;

/// <summary>A package recorder's results by frame slot, from the recording that captured one to the node's proof that the
/// submission carrying it completed. A result is captured with its recording (<see cref="Record"/>), goes in flight when
/// the node reports the slot submitted (<see cref="Submitted"/>), and is delivered only when the node reports that slot's
/// submission complete (<see cref="Completed"/>), which the node does after waiting the slot and never for a submission a
/// device loss interrupted. A submission that never reached the queue is reported abandoned instead
/// (<see cref="Abandoned"/>), and its result is dropped. A capture that never reached a submission is discarded at the
/// slot's next completion, since the node completes a slot before recording into it again. No fence is read here, and a
/// package never receives one (<see cref="IRenderGraphPackageReadback"/>): only the node proves a slot, since a reusable
/// slot fence reads signaled after a loss's teardown drain.
/// <para>Every result carries the instance's generation it was recorded under (<see cref="RenderGraphGeneration"/>).
/// A result whose generation has ended by the time it would be submitted or delivered goes to the abandon callback (the
/// discard callback when none was given), never to submission or completion: what was recorded before the instance's
/// withdrawal reset publishes nothing into what replaced it. Single-threaded, on the frame thread.</para></summary>
/// <typeparam name="T">The captured result: a readback's destination and request, a publication, a submission's
/// identities.</typeparam>
public sealed class RenderGraphSlotResults<T> : IRenderGraphSlotObserver {
    private readonly Entry[] m_recorded;
    private readonly Entry[] m_submitted;
    private readonly RenderGraphGeneration m_generation;
    private readonly Action<T> m_complete;
    private readonly Action<T>? m_submit;
    private readonly Action<T>? m_discard;
    private readonly Action<T>? m_abandon;

    /// <summary>Initializes a new instance of the <see cref="RenderGraphSlotResults{T}"/> class.</summary>
    /// <param name="slots">The frames the recorder's graph keeps in flight; positive.</param>
    /// <param name="generation">The generation of the instance the recorder records for
    /// (<see cref="RenderGraphPackageRecorderContext.Generation"/>), against which every result is delivered.</param>
    /// <param name="complete">Receives a result once its submission is proven complete.</param>
    /// <param name="submit">Receives a result as its recording is submitted, or null.</param>
    /// <param name="discard">Receives a capture that never reached a submission, or null.</param>
    /// <param name="abandon">Receives a submitted result whose submission was abandoned (<see cref="Abandoned"/>) or
    /// whose generation ended, or null for <paramref name="discard"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="slots"/> is not positive.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="generation"/> or <paramref name="complete"/> is
    /// null.</exception>
    public RenderGraphSlotResults(int slots, RenderGraphGeneration generation, Action<T> complete, Action<T>? submit = null, Action<T>? discard = null, Action<T>? abandon = null) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(slots);
        ArgumentNullException.ThrowIfNull(generation);
        ArgumentNullException.ThrowIfNull(complete);
        m_recorded = new Entry[slots];
        m_submitted = new Entry[slots];
        m_generation = generation;
        m_complete = complete;
        m_submit = submit;
        m_discard = discard;
        m_abandon = abandon;
    }

    /// <summary>Captures a result with the slot's recording under the instance's current generation, discarding any
    /// earlier capture of the slot that never reached a submission.</summary>
    /// <param name="slot">The frame slot recorded into.</param>
    /// <param name="result">The captured result.</param>
    public void Record(int slot, T result) {
        Withdraw(slot: slot);
        m_recorded[slot] = new Entry(Has: true, Value: result, Generation: m_generation.Current);
    }
    /// <summary>Discards the slot's capture that has not reached a submission, if any.</summary>
    /// <param name="slot">The frame slot.</param>
    public void Withdraw(int slot) {
        if (!m_recorded[slot].Has) { return; }
        var earlier = m_recorded[slot].Value;

        m_recorded[slot] = default;
        m_discard?.Invoke(earlier);
    }
    /// <summary>Reports the slot's recording submitted: its capture goes in flight. A slot with no capture since its last
    /// submission submits nothing, and a capture whose generation ended goes to the abandon callback.</summary>
    /// <param name="slot">The submitted frame slot.</param>
    public void Submitted(int slot) {
        if (!m_recorded[slot].Has) { return; }
        var recorded = m_recorded[slot];

        m_recorded[slot] = default;
        // The node completes a slot before recording into it, so an earlier submission still held here was completed by
        // that same proof.
        Deliver(slot: slot);
        if (recorded.Generation != m_generation.Current) {
            (m_abandon ?? m_discard)?.Invoke(recorded.Value);
            return;
        }
        m_submitted[slot] = recorded;
        m_submit?.Invoke(recorded.Value);
    }
    /// <summary>Reports the slot's previous submission complete: its result is delivered, unless its generation ended,
    /// and a capture that never reached a submission is discarded. Completing a slot again delivers nothing.</summary>
    /// <param name="slot">The frame slot whose previous submission completed.</param>
    public void Completed(int slot) {
        Withdraw(slot: slot);
        Deliver(slot: slot);
    }
    /// <summary>Reports the slot's previous submission abandoned: it never reached the queue, so a result it carried is
    /// handed to the abandon callback (the discard callback when none was given), never to completion, and a capture that
    /// never reached a submission is discarded.</summary>
    /// <param name="slot">The frame slot whose previous submission was abandoned.</param>
    public void Abandoned(int slot) {
        Withdraw(slot: slot);
        if (!m_submitted[slot].Has) { return; }
        var submitted = m_submitted[slot].Value;

        m_submitted[slot] = default;
        (m_abandon ?? m_discard)?.Invoke(submitted);
    }
    /// <summary>Gives up every slot as the recorder is released: captures are discarded and every result still in flight
    /// goes to <paramref name="unproven"/>, never to completion.</summary>
    /// <param name="unproven">Receives each in-flight result, or null to drop them.</param>
    public void Release(Action<T>? unproven = null) {
        for (var slot = 0; (slot < m_submitted.Length); slot++) {
            Withdraw(slot: slot);
            if (!m_submitted[slot].Has) { continue; }
            var submitted = m_submitted[slot].Value;

            m_submitted[slot] = default;
            unproven?.Invoke(submitted);
        }
    }

    // The one door to completion: a result recorded under an ended generation is abandoned, never completed.
    private void Deliver(int slot) {
        if (!m_submitted[slot].Has) { return; }
        var submitted = m_submitted[slot];

        m_submitted[slot] = default;
        if (submitted.Generation != m_generation.Current) {
            (m_abandon ?? m_discard)?.Invoke(submitted.Value);
            return;
        }
        m_complete(submitted.Value);
    }

    private readonly record struct Entry(bool Has, T Value, long Generation);
}
