namespace Puck.World.Server;

public sealed partial class WorldOutputHub {
    // One attached narration sink slot, the same lease shape the typed-lane Subscription above uses. A class (not a
    // struct) so the lease AttachNarrationSink returns is this object — no separate handle to invalidate.
    private sealed class NarrationSubscription(WorldOutputHub hub, IWorldNarrationSink sink) : IDisposable {
        public readonly IWorldNarrationSink Sink = sink;
        public bool Active = true;

        public void Dispose() {
            lock (hub.m_narrationLock) {
                if (!Active) {
                    return;
                }

                Active = false;
                hub.m_activeNarrationCount--;
            }
        }
    }

    // Guards every field below. Unlike the typed lane above (exclusive with the tick thread by the caller's own
    // discipline — see the class remarks), a narration line can originate off the tick thread entirely (a peer
    // host's own connection-handling tasks narrate a listen/admit/disconnect line directly), so this lane keeps its
    // own lock rather than leaning on that same discipline.
    private readonly Lock m_narrationLock = new();
    private readonly List<NarrationSubscription> m_narration = new();

    private int m_activeNarrationCount;

    // A kind of line every instance of a world says alike as it settles (each of a card room's twelve sessions, each
    // television asking a library for a title it lacks), whose first line printed in full and whose later ones are
    // counted (NarrateFolded), with the tick the latest was counted at and the instance it named.
    private sealed class FoldedKind(string channel, string alike) {
        public string Channel { get; } = channel;
        public string Alike { get; } = alike;
        public int Count { get; set; }
        public ulong LastTick { get; set; }
        public string? LastSubject { get; set; }
    }
    /// <summary>The ticks a folded kind goes without another line before its count prints.</summary>
    public const ulong FoldQuietTicks = 60UL;
    private readonly Dictionary<string, FoldedKind> m_folds = new(comparer: StringComparer.Ordinal);
    // The latest tick a snapshot was delivered for, which a counted line is stamped with.
    private ulong m_foldTick;
    // Nonzero on the thread currently running a Narrate fan-out, so a sink that itself calls AttachNarrationSink
    // from inside its own Narrate refuses rather than mutating the list Narrate is still enumerating.
    private int m_narrationDepth;

    /// <summary>Gets a value indicating whether at least one narration sink is attached — lets a caller skip
    /// formatting a line nobody would receive. Reflects only active subscribers.</summary>
    public bool HasNarrationSink => (Volatile.Read(location: ref m_activeNarrationCount) > 0);

    /// <summary>Adds a narration sink, delivered every subsequent <see cref="Narrate"/> call until either the
    /// process ends or the returned lease is disposed.</summary>
    /// <param name="sink">The sink to add.</param>
    /// <returns>A lease that detaches <paramref name="sink"/> when disposed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sink"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">Called from the thread currently running a <see cref="Narrate"/>
    /// fan-out.</exception>
    public IDisposable AttachNarrationSink(IWorldNarrationSink sink) {
        ArgumentNullException.ThrowIfNull(argument: sink);

        lock (m_narrationLock) {
            if (m_narrationDepth != 0) {
                throw new InvalidOperationException(message: "WorldOutputHub.AttachNarrationSink was called from the thread running a Narrate fan-out; attach before or after a call, never during.");
            }

            var subscription = new NarrationSubscription(
                hub: this,
                sink: sink
            );

            m_narration.Add(item: subscription);
            m_activeNarrationCount++;

            return subscription;
        }
    }
    /// <summary>Narrates a line every instance of a world says alike, once for all of them: the first of its kind is
    /// delivered in full (<see cref="Narrate"/>), each later one is counted, and once the kind has gone
    /// <see cref="FoldQuietTicks"/> delivered ticks without another, one line says how many more were alike and names
    /// the last; a kind that speaks again after that prints in full again. Counts follow delivered ticks, never a clock,
    /// so a transcript reads the same on every run.</summary>
    /// <param name="channel">The narration's channel tag.</param>
    /// <param name="kind">What makes two lines alike, such as <c>machine:no-title:3</c>.</param>
    /// <param name="subject">The instance the line names.</param>
    /// <param name="text">The line, delivered when it is the first of its kind.</param>
    /// <param name="alike">The counted lines' description, read after their count: <c>machines whose library holds no
    /// title 3</c>.</param>
    public void NarrateFolded(string channel, string kind, string subject, string text, string alike) {
        if (!HasNarrationSink) {
            return;
        }

        lock (m_narrationLock) {
            if (m_folds.TryGetValue(key: kind, value: out var fold)) {
                fold.Count++;
                fold.LastSubject = subject;
                fold.LastTick = m_foldTick;

                return;
            }

            m_folds.Add(key: kind, value: new FoldedKind(alike: alike, channel: channel) { LastTick = m_foldTick });
        }

        Narrate(channel: channel, text: text);
    }
    /// <summary>Stamps the folds (<see cref="NarrateFolded"/>) with a tick and narrates the count of each kind that has
    /// gone <see cref="FoldQuietTicks"/> without another line. A hub settles its folds at each snapshot it delivers; a
    /// peer's hub that delivers none (the machine host's) is settled by its owner's own steps.</summary>
    /// <param name="tick">The tick, which only grows.</param>
    public void SettleFolds(ulong tick) {
        List<FoldedKind>? settled = null;

        lock (m_narrationLock) {
            m_foldTick = tick;
            if (m_folds.Count == 0) { return; }

            foreach (var (kind, fold) in m_folds) {
                if ((tick - fold.LastTick) < FoldQuietTicks) { continue; }

                _ = m_folds.Remove(key: kind);
                if (fold.Count > 0) { (settled ??= []).Add(item: fold); }
            }
        }
        foreach (var fold in (settled ?? [])) {
            Narrate(channel: fold.Channel, text: $"[{fold.Channel}: {fold.Count} more {fold.Alike}, the last {fold.LastSubject}]");
        }
    }
    /// <summary>Formats and delivers one narration line to every attached sink, doing neither when
    /// <see cref="HasNarrationSink"/> is <see langword="false"/> — the deterministic core's replacement for an
    /// unconditional <c>Console.Error.WriteLine($"...")</c>. A faulting sink is detached without itself being
    /// narrated about (narrating a sink's own fault back through the sink that just faulted risks the same
    /// exception again); it simply stops receiving further lines. Safe to call from any thread — a peer host's own
    /// connection-handling tasks narrate without hopping to the tick thread first.</summary>
    /// <param name="channel">The narration's channel tag.</param>
    /// <param name="text">The line's text. A caller on a hot path formats it under <see cref="HasNarrationSink"/>,
    /// so nothing is formatted, and no closure allocated, while no sink is attached.</param>
    /// <param name="stream">The console stream the line belongs on.</param>
    public void Narrate(string channel, string text, WorldNarrationStream stream = WorldNarrationStream.Error) {
        if (!HasNarrationSink) {
            return;
        }

        var narration = new WorldNarration(
            Channel: channel,
            Stream: stream,
            Text: text
        );

        lock (m_narrationLock) {
            m_narrationDepth++;

            try {
                var writeIndex = 0;

                for (var readIndex = 0; (readIndex < m_narration.Count); readIndex++) {
                    var subscription = m_narration[readIndex];

                    if (!subscription.Active) {
                        continue;
                    }

                    try {
                        subscription.Sink.Narrate(narration: in narration);
                    } catch {
                        subscription.Active = false;
                        m_activeNarrationCount--;

                        continue;
                    }

                    if (subscription.Active) {
                        m_narration[writeIndex++] = subscription;
                    }
                }

                if (writeIndex < m_narration.Count) {
                    m_narration.RemoveRange(
                        index: writeIndex,
                        count: (m_narration.Count - writeIndex)
                    );
                }
            } finally {
                m_narrationDepth--;
            }
        }
    }
}
