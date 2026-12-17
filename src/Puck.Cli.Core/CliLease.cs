using System.Diagnostics;
using System.Globalization;
using Puck.Abstractions;
using Puck.Confinement;
using Puck.Hosting;
using Puck.Maths;
using static Puck.Hosting.LeaseFiles;
using static Puck.Hosting.LiveFiles;

namespace Puck.Cli;

/// <summary>Serializes lane work under a shared checkout's lease directory, rotating admission between lanes.</summary>
public sealed class CliLease : IDisposable {
    /// <summary>How long a run waits in a machine-wide lease queue before it is refused, when its caller names no other.
    /// Holders run long (a heavy suite can take half an hour under load, a GPU leg is time-boxed to twenty minutes) and
    /// queues are several deep, so refusing sooner throws away work that was only waiting its turn. A wait is never part
    /// of what a run's own timeout measures: the lease wait and the work under the lease have separate limits.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromHours(hours: 2);
    /// <summary>How long a quiet reservation waits, when its caller names no other, for the holders it drains to finish:
    /// once queued it holds every other lane's new grants back, so its wait is short where an ordinary wait is long.</summary>
    public static readonly TimeSpan QuietWait = TimeSpan.FromMinutes(minutes: 10);

    /// <summary>How often a wait that has said nothing new repeats where it stands, so a long queue is seen to be alive.</summary>
    private static readonly TimeSpan Heartbeat = TimeSpan.FromMinutes(minutes: 5);

    private readonly FileStream m_gate;
    private readonly string m_directory;
    private readonly List<CliLease> m_children = [];

    private bool m_disposed;

    private CliLease(FileStream gate, string directory) {
        m_gate = gate;
        m_directory = directory;
    }

    /// <summary>Acquires a named lease, waiting at most the supplied interval.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="name">The resource: build (one World store build at a time), gpu or heavy.</param>
    /// <param name="holder">The lane name.</param>
    /// <param name="wait">The maximum wait.</param>
    /// <param name="clock">The deadline and stale-age clock.</param>
    /// <param name="checkout">The checkout the holder works in, recorded beside its holder file and ticket so a reader
    /// (<c>puck worktrees status</c>) can tell which worktree holds or waits for the lease whatever the holder is called.</param>
    /// <param name="cancellationToken">Cancels acquisition.</param>
    /// <param name="ancestor">Recognizes a live ancestor holder by PID and start ticks, allowing a serialized child lease.</param>
    /// <param name="lane">The lane the holder works for, which admission rotates between; null takes the holder's first word.</param>
    /// <param name="admission">Optional host judgement: unreserved while queued without a hold, then a nonwaiting
    /// reservation under the guard. A failed reservation parks the same ticket without serving its lane. The heavy and gpu
    /// leases share their slots (<see cref="LeaseFiles.SharedSlots"/>) only between holders this judgement admits: without one, a hold
    /// is exclusive, since nothing measures whether a second would fit.</param>
    /// <param name="device">Whether the held work opens a GPU device, recorded beside its holder with whether an
    /// <paramref name="admission"/> granted it (<see cref="AdmittedHolds"/>), so another process's device admission waits for it
    /// from the grant, before its device process appears.</param>
    /// <param name="exclusive">Whether a hold of a lease that shares its slots (gpu, heavy) runs alone: it waits for every slot
    /// to drain and keeps the others empty while it holds, as a timing leg needs.</param>
    /// <returns>The held lease.</returns>
    /// <exception cref="ArgumentException">The name, holder, lane, checkout or wait is invalid.</exception>
    /// <exception cref="TimeoutException">The lease remains held at the deadline.</exception>
    /// <exception cref="LeaseProtocolException">The lease directory records a newer lease protocol than <see cref="Protocol"/>.</exception>
    public static Task<CliLease> AcquireAsync(string root, string name, string holder, TimeSpan wait, TimeProvider clock, string checkout, CancellationToken cancellationToken = default, Func<int, long, bool>? ancestor = null, string? lane = null, Func<bool, TimeSpan, CancellationToken, Task<bool>>? admission = null, bool device = false, bool exclusive = false) {
        if (name is not ("build" or "gpu" or "heavy")) { throw new ArgumentException(message: "Use AcquireQuietAsync for a measurement reservation.", paramName: nameof(name)); }
        return AcquireCoreAsync(ancestor: ancestor, cancellationToken: cancellationToken, checkout: checkout, clock: clock, holder: holder, lane: lane, name: name, quiet: null, root: root, wait: wait, admission: admission, hold: new Hold(Admitted: (admission is not null), Device: device, Exclusive: (exclusive || (admission is null))));
    }
    /// <summary>Queues a priority measurement window, then drains and holds all three resources. One deadline bounds acquisition;
    /// current work is never killed. The returned lease releases the resources before releasing the priority reservation.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="holder">The measurement holder.</param>
    /// <param name="wait">The total acquisition bound.</param>
    /// <param name="clock">The deadline clock.</param>
    /// <param name="checkout">The checkout the measurement runs in, recorded beside each lease it holds.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <param name="ancestor">Recognizes nested measurement processes.</param>
    /// <param name="lane">The lane, or null for the holder's first word.</param>
    /// <param name="progress">Receives each wait line (which lease it waits for, and on whom); null writes them to standard
    /// error.</param>
    /// <returns>The priority reservation holding heavy, build and gpu.</returns>
    public static async Task<CliLease> AcquireQuietAsync(string root, string holder, TimeSpan wait, TimeProvider clock, string checkout, CancellationToken cancellationToken = default, Func<int, long, bool>? ancestor = null, string? lane = null, Action<string>? progress = null) {
        var started = clock.GetTimestamp();
        var quiet = await AcquireCoreAsync(ancestor: ancestor, cancellationToken: cancellationToken, checkout: checkout, clock: clock, holder: holder, lane: lane, name: QuietReservation.Lease, quiet: null, root: root, wait: wait, progress: progress).ConfigureAwait(continueOnCapturedContext: false);

        try {
            foreach (var name in QuietReservation.Drained) {
                var remaining = (wait - clock.GetElapsedTime(startingTimestamp: started));

                quiet.m_children.Add(item: await AcquireCoreAsync(ancestor: ancestor, cancellationToken: cancellationToken, checkout: checkout, clock: clock, holder: holder, lane: lane, name: name, quiet: quiet, root: root, wait: ((remaining > TimeSpan.Zero) ? remaining : TimeSpan.Zero), progress: progress).ConfigureAwait(continueOnCapturedContext: false));
            }
            return quiet;
        } catch { quiet.Dispose(); throw; }
    }
    /// <summary>Records the foreign load the machine's background kept up while this quiet reservation settled, beside its
    /// holder file, so every reading taken beneath it judges its load above that baseline
    /// (<see cref="QuietReservation.Baseline"/>).</summary>
    /// <param name="baseline">The foreign load over the settle; an unknown load records nothing.</param>
    /// <exception cref="InvalidOperationException">This lease is not a quiet reservation, or it was released.</exception>
    public void RecordBaseline(ForeignLoad baseline) {
        if (m_disposed || !string.Equals(a: Path.GetFileName(path: m_directory), b: QuietReservation.Lease, comparisonType: StringComparison.Ordinal) || (ReadHolder(directory: m_directory) is not { } holder)) {
            throw new InvalidOperationException(message: "Only a held quiet reservation records a settle baseline.");
        }
        if (QuietReservation.BaselineSidecar(baseline: baseline, holder: holder) is { } contents) { WriteMetadata(contents: contents, path: Path.Combine(path1: m_directory, path2: QuietReservation.BaselineFile)); }
    }
    private static async Task<CliLease> AcquireCoreAsync(string root, string name, string holder, TimeSpan wait, TimeProvider clock, string checkout, CancellationToken cancellationToken, Func<int, long, bool>? ancestor, string? lane, CliLease? quiet, Func<bool, TimeSpan, CancellationToken, Task<bool>>? admission = null, Hold? hold = null, Action<string>? progress = null) {
        if ((name is not ("build" or "gpu" or "heavy" or "quiet")) || string.IsNullOrWhiteSpace(value: holder) || holder.Contains(value: '\n') || holder.Contains(value: '\r') || (wait < TimeSpan.Zero)
            || ((lane is not null) && (string.IsNullOrWhiteSpace(value: lane) || lane.Contains(value: '\n') || lane.Contains(value: '\r')))
            || string.IsNullOrWhiteSpace(value: checkout) || checkout.Contains(value: '\n') || checkout.Contains(value: '\r')) {
            throw new ArgumentException(message: "A lease requires build, gpu or heavy, a single-line holder, lane and checkout, and a nonnegative wait.");
        }
        lane = (lane?.Trim() ?? DefaultLane(holder: holder));
        checkout = Puck.Abstractions.PuckPaths.Slashed(path: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: checkout)));
        Directory.CreateDirectory(path: root);
        var request = new Request(Ancestor: Remembered(ancestor: ancestor), Checkout: checkout, Clock: clock, Holder: holder, Lane: lane, Name: name, Quiet: quiet, Root: root, Hold: (hold ?? new Hold(Admitted: false, Device: false, Exclusive: true)));
        var started = clock.GetTimestamp();
        string? reported = null;
        var reportedAt = started;
        Ticket? ticket = null;
        var ready = admission is null;

        try {
            do {
                cancellationToken.ThrowIfCancellationRequested();
                var pass = await PassAsync(cancellationToken: cancellationToken, request: request, ticket: ticket, ready: ready, judge: admission).ConfigureAwait(continueOnCapturedContext: false);

                ticket = pass.Ticket;
                var remaining = (wait - clock.GetElapsedTime(startingTimestamp: started));
                if (pass.Lease is { } lease) { return lease; }
                if (pass.RetryAdmission) {
                    ready = false;
                    if (remaining <= TimeSpan.Zero) { throw new HostAdmissionRefusedException(step: holder); }
                }
                if (!ready && ticket is not null) {
                    if (!await admission!(false, remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, cancellationToken).ConfigureAwait(false)) {
                        throw new HostAdmissionRefusedException(step: holder);
                    }
                    ready = true;
                    continue;
                }

                if (remaining <= TimeSpan.Zero) { throw new TimeoutException(message: $"{name} lease is held or queued at {CliPaths.ToDisplay(fullPath: (pass.Directory ?? Path.Combine(path1: root, path2: name)))}; use --wait <seconds> to wait."); }
                var ahead = pass.Place.Ahead;
                var report = $"lease: {holder} waiting for {name} lease{((pass.Directory is null) ? " behind the admission lock" : (pass.Measurement ? " for the measurement window" : ((pass.HeldBy is null) ? ((ahead == 0) ? " held by another holder" : string.Empty) : $" held by {pass.HeldBy}")))}{((ahead == 0) ? string.Empty : $"; {ahead} queued ahead, lane {lane} is {pass.Place.Position} of {pass.Place.Lanes} in the round")}.";

                if ((reported != report) || (clock.GetElapsedTime(startingTimestamp: reportedAt) >= Heartbeat)) {
                    var waited = clock.GetElapsedTime(startingTimestamp: started);

                    var line = ((waited < Heartbeat) ? report : $"{report[..^1]} (waited {waited.TotalMinutes.ToString(format: "0", provider: CultureInfo.InvariantCulture)} min).");

                    if (progress is null) { Console.Error.WriteLine(value: line); } else { progress(obj: line); }
                    reported = report;
                    reportedAt = clock.GetTimestamp();
                }
                await Task.Delay(delay: ((remaining < TimeSpan.FromMilliseconds(milliseconds: 100)) ? remaining : TimeSpan.FromMilliseconds(milliseconds: 100)), timeProvider: clock, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            } while (true);
        } finally {
            Leave(ticket: ticket?.Path);
        }
    }

    /// <summary>What one acquisition asks for, fixed for its whole wait.</summary>
    private sealed record Request(string Root, string Name, string Holder, string Lane, string Checkout, TimeProvider Clock, CliLease? Quiet, Func<int, long, bool>? Ancestor, Hold Hold);
    /// <summary>What a granted hold records beside its holder for other processes' admission: whether host admission granted it,
    /// whether its work opens a device, and whether it runs alone in a lease that shares its slots.</summary>
    private sealed record Hold(bool Admitted, bool Device, bool Exclusive);
    /// <summary>A waiter's ticket: its file and the queue directory it was taken in.</summary>
    private sealed record Ticket(string Path, string Queue);
    /// <summary>What one pass through the grant door decided: the lease when granted, the ticket the waiter holds now, and
    /// what a wait line names. <see cref="Directory"/> is null when the admission lock stayed busy past its bound.</summary>
    private readonly record struct Pass(CliLease? Lease, Ticket? Ticket, string? Directory, Place Place, string? HeldBy, bool Measurement, bool RetryAdmission = false);
    /// <summary>How an acquisition reaches its grant. A <see cref="Root"/> acquisition takes the lease itself and waits while a
    /// quiet reservation is queued or held. A <see cref="Nested"/> one runs under a live ancestor that holds the lease, proved by
    /// that holder's guard and its process identity, and takes a child lease that quiet never blocks: a current holder's
    /// process tree always finishes. A <see cref="Quiet"/> one is the measurement reservation itself or a resource it drains.</summary>
    private enum Route { Root, Nested, Quiet }

    /// <summary>The one decision of how an acquisition is granted, made afresh under the admission lock on every pass: an ancestor
    /// that held the lease when the waiter queued may have released it since, so a route is never carried over.</summary>
    private static (Route Route, string Directory) Decide(Request request, DateTimeOffset now) {
        var directory = Path.Combine(path1: request.Root, path2: request.Name);
        // An outer `puck lease` still owns the machine lease. Its descendants compete for one child lease beside the slot it
        // holds instead of waiting on their parent; siblings never borrow each other's hold. The proof is the parent's guard,
        // held now, and a holder identity (process id and start ticks) that is this process's ancestor; metadata alone proves
        // nothing.
        bool AncestorHolds(string slot) => (request.Ancestor is { } ancestor) && (ReadHolder(directory: slot) is { } holder) && (Identity(lines: holder) is { } identity) && GuardHeld(directory: slot, holder: holder, now: now) && ancestor(identity.Pid, identity.Ticks);

        if (SlotsOf(root: request.Root, name: request.Name).FirstOrDefault(predicate: AncestorHolds) is { } held) {
            directory = (held + ChildSuffix);
            while (AncestorHolds(slot: directory)) { directory += ChildSuffix; }
            return (Route.Nested, directory);
        }
        return ((((request.Quiet is not null) || (request.Name == "quiet")) ? Route.Quiet : Route.Root), directory);
    }

    // A lease's slots are LeaseFiles.SlotsOf: queue and rotation stay the lease's, shared by every slot, so lanes rotate
    // through one queue however many holders run. Host admission, never the slot count, decides how many run.

    /// <summary>The lock every ticket registration, protocol stamp and grant is made under. It is held for one pass and never
    /// across a wait.</summary>
    private const string AdmissionGuard = "admission.guard";

    /// <summary>How long a pass waits for <see cref="AdmissionGuard"/>, which another process holds only for its own pass; a
    /// pass that cannot take it counts as a pass without a grant, so even <c>--wait 0</c> is decided on the lease itself.</summary>
    private static readonly TimeSpan AdmissionLockBound = TimeSpan.FromSeconds(seconds: 30);

    /// <summary>Remembers an ancestry verdict per holder identity for one acquisition, whose passes run one at a time, so the
    /// process-tree walk stays out of the admission lock after the first pass that meets a holder: a process identified by id
    /// and start ticks is this process's ancestor for its whole life or never, and the guard check beside the verdict on every
    /// pass says whether that holder still holds.</summary>
    private static Func<int, long, bool>? Remembered(Func<int, long, bool>? ancestor) {
        if (ancestor is null) { return null; }
        var verdicts = new Dictionary<(int, long), bool>();

        return (pid, ticks) => {
            if (!verdicts.TryGetValue(key: (pid, ticks), value: out var verdict)) { verdicts[(pid, ticks)] = verdict = ancestor(pid, ticks); }
            return verdict;
        };
    }
    /// <summary>Takes the admission lock, bounded, and passes through the grant door once.</summary>
    private static async Task<Pass> PassAsync(Request request, Ticket? ticket, CancellationToken cancellationToken, bool ready = true, Func<bool, TimeSpan, CancellationToken, Task<bool>>? judge = null) {
        var asked = Stopwatch.GetTimestamp();

        using var admission = await FileLock.AcquireAsync(cancellationToken: cancellationToken, expired: () => (Stopwatch.GetElapsedTime(startingTimestamp: asked) >= AdmissionLockBound), path: Path.Combine(path1: request.Root, path2: AdmissionGuard)).ConfigureAwait(continueOnCapturedContext: false);

        if (admission is null) { return new Pass(Directory: null, HeldBy: null, Lease: null, Measurement: false, Place: default, Ticket: ticket); }
        var pass = TryAcquire(request: request, ticket: ticket, ready: ready);
        if (pass.Lease is not { } lease) { return pass; }
        try {
            // Reservation is a single reading, never a capacity wait under either exclusive guard.
            if (judge is null || await judge(true, TimeSpan.Zero, cancellationToken).ConfigureAwait(false)) {
                Serve(lane: request.Lane, rotation: pass.Directory + ".rotation");
                return pass;
            }
            Block(pass.Ticket!.Path);
        } catch { lease.Dispose(); throw; }
        lease.Dispose();
        return pass with { Lease = null, RetryAdmission = true };
    }

    /// <summary>The lease protocol this CLI speaks. Every CLI copy on a machine shares the lease root, so two copies must agree on
    /// what its files mean: holders, tickets and sidecars, rotation, the quiet reservation, the child layout, the shared
    /// slots of the heavy and gpu leases and the hold each records for admission (<see cref="AdmittedHolds"/>), the idle marks
    /// (<see cref="StartIdleness"/>), and how host admission classifies the processes it waits on
    /// (<c>HostProcesses</c>). Raise it in any change to one of those meanings: a copy built before the change then refuses by
    /// name instead of deadlocking against a newer one.</summary>
    public const int Protocol = 9;

    private const string ProtocolFile = "protocol";

    /// <summary>Reads the lease protocol a lease root records: the highest any CLI that queued there spoke; zero when none has
    /// recorded one.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <returns>The recorded protocol.</returns>
    public static int RecordedProtocol(string root) => ProtocolOf(lines: ReadLines(path: Path.Combine(path1: root, path2: ProtocolFile)));

    private static int ProtocolOf(string[]? lines) =>
        (((lines is [var line, ..]) && int.TryParse(s: line, provider: CultureInfo.InvariantCulture, result: out var recorded)) ? recorded : 0);

    private static bool NeedsResolver(string[]? lines, CliLeaseSpeaker build) =>
        CliLeaseSpeaker.Read(lines: lines) is not { } named || named.LauncherProtocol < build.LauncherProtocol ||
        ((named.LauncherProtocol == build.LauncherProtocol) && (named.ResolverCapability < build.ResolverCapability)) ||
        named.PublishedKey(store: Path.GetDirectoryName(path: build.Directory)!) is null;

    /// <summary>Offer the running publication to future misses, even when the invoking command never queues.
    /// Only a lease request can raise the lease protocol. A busy guard or a read-only checkout defers the offer.</summary>
    public static void OfferResolver(string root, string checkout) {
        var lines = ReadLines(path: Path.Combine(path1: root, path2: ProtocolFile));

        if ((ProtocolOf(lines: lines) != Protocol) || (CliRevision.LeaseSpeaker is not { } build) ||
            !NeedsResolver(lines: lines, build: build) || checkout.Contains(value: '\n') || checkout.Contains(value: '\r')) { return; }
        try {
            using var admission = FileLock.TryAcquire(path: Path.Combine(path1: root, path2: AdmissionGuard));

            if (admission is not null) {
                AgreeOnProtocol(root: root, checkout: PuckPaths.Slashed(path: checkout), offerOnly: true);
            }
        } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
            // This command needs no lease. A later launch can offer the same publication.
        }
    }

    /// <summary>Refuses a lease root a newer CLI has stamped, and raises an older stamp to this CLI's protocol. Called only under
    /// <see cref="AdmissionGuard"/>, so a raise and every grant under the old protocol are ordered.
    /// <para>The record's lines are the protocol, the revision and checkout of a CLI speaking it, and, when that CLI runs
    /// from a published build, its directory and launcher protocol. For the same lease protocol keep the live build
    /// with the newest resolver. An old resolver cannot build a checkout requiring a newer launcher.</para></summary>
    private static void AgreeOnProtocol(string root, string checkout, bool offerOnly = false) {
        var path = Path.Combine(path1: root, path2: ProtocolFile);
        var lines = ReadLines(path: path);
        var recorded = ProtocolOf(lines: lines);

        if (offerOnly && (recorded != Protocol)) { return; }
        if (recorded > Protocol) { throw new LeaseProtocolException(recorded: recorded, root: root, spoken: Protocol); }
        var build = CliRevision.LeaseSpeaker;

        // Backfill a legacy record even if the protocol itself did not change.
        if ((recorded < Protocol) || (lines is not [_, _, _, ..]) ||
            ((build is not null) && NeedsResolver(lines: lines, build: build))) {
            var stamp = BuildStamp.Running;

            WriteMetadata(contents: $"{Protocol.ToString(provider: CultureInfo.InvariantCulture)}\n{stamp.Revision ?? "unknown"}{(stamp.Dirty ? $" dirty:{stamp.Tree}" : "")}\n{checkout}\n{build?.Lines}", path: path);
        }
    }
    /// <summary>Where a caller can run a CLI known to speak the newer lease protocol.</summary>
    public static string ProtocolAdvice(string root, int recorded) =>
        (ReadLines(path: Path.Combine(path1: root, path2: ProtocolFile)) is [var line, var revision, var checkout, ..]) && (line == recorded.ToString(provider: CultureInfo.InvariantCulture))
            ? $"Run 'puck lease list' in {checkout} (recorded by {revision}), or merge that revision and rerun puck here."
            : $"The older record names no revision. Run 'puck lease list' from the integration tip and merge a revision speaking protocol {recorded} or later.";
    /// <summary>Whether a quiet reservation is queued or held: a live quiet ticket, or the quiet guard taken.</summary>
    private static bool QuietPending(string root, DateTimeOffset now) {
        var directory = Path.Combine(path1: root, path2: "quiet");
        var queue = (directory + ".queue");

        PruneReleased(directory: directory);

        // Placing a ticket name no waiter holds counts every live ticket ahead of it.
        return ((Directory.Exists(path: queue) && (Admission(now: now, rotation: (directory + ".rotation"), ticket: Path.Combine(path1: queue, path2: "probe")).Ahead > 0))
            || GuardHeld(directory: directory, holder: (ReadHolder(directory: directory) ?? []), now: now));
    }

    /// <summary>One live waiter in a lease queue.</summary>
    /// <param name="Id">The ticket's sequence number, without padding.</param>
    /// <param name="Holder">The holder name the waiter gave.</param>
    /// <param name="Lane">The lane the waiter works for.</param>
    /// <param name="Ahead">How many admissions come before this ticket's.</param>
    /// <param name="Position">The ticket's lane's turn among the queued lanes in the current round.</param>
    /// <param name="Lanes">How many lanes are queued.</param>
    /// <param name="Since">When the waiter took the ticket, or null when its time is unreadable.</param>
    /// <param name="Checkout">The checkout the waiter works in, or null when its writer recorded none.</param>
    /// <param name="AdmissionBlocked">Whether this ticket is parked for host headroom and skipped by grants.</param>
    public sealed record LeaseTicket(string Id, string Holder, string Lane, int Ahead, int Position, int Lanes, DateTimeOffset? Since = null, string? Checkout = null, bool AdmissionBlocked = false);
    /// <summary>One holder of a lease: the only one for build and gpu, one per held slot for heavy.</summary>
    /// <param name="Holder">The holder name.</param>
    /// <param name="Lane">The holder's lane.</param>
    /// <param name="Alive">Whether a process holds the slot's guard lock, the lock that decides ownership; false for a
    /// holder file no process holds the lock for.</param>
    /// <param name="Since">When the holder acquired the lease, or null when its time is unreadable.</param>
    /// <param name="Checkout">The checkout the holder works in, or null when its writer recorded none.</param>
    /// <param name="Exclusive">Whether the holder runs alone in a lease that shares its slots.</param>
    public sealed record LeaseHolder(string Holder, string Lane, bool Alive, DateTimeOffset? Since, string? Checkout, bool Exclusive = false);
    /// <summary>What a lease directory shows at one moment.</summary>
    /// <param name="Holders">Every holder, in slot order; empty when nothing holds the lease.</param>
    /// <param name="Queue">The live waiters in queue order.</param>
    public sealed record LeaseState(IReadOnlyList<LeaseHolder> Holders, IReadOnlyList<LeaseTicket> Queue) {
        /// <summary>Gets the first holder's name, or null when nothing holds the lease.</summary>
        public string? Holder => Holders.FirstOrDefault()?.Holder;
        /// <summary>Gets the first holder's lane, or null when nothing holds the lease.</summary>
        public string? Lane => Holders.FirstOrDefault()?.Lane;
        /// <summary>Gets whether a process holds the first holder's guard lock; false when nothing holds the lease.</summary>
        public bool HolderAlive => Holders.FirstOrDefault()?.Alive ?? false;
        /// <summary>Gets when the first holder acquired the lease, or null when nothing holds it or its time is unreadable.</summary>
        public DateTimeOffset? Since => Holders.FirstOrDefault()?.Since;
        /// <summary>Gets the checkout the first holder works in, or null when nothing holds the lease or its writer recorded
        /// none.</summary>
        public string? Checkout => Holders.FirstOrDefault()?.Checkout;
    }

    /// <summary>Inspects a lease without taking a ticket, removing dead tickets or writing rotation. An unlocked
    /// holder's metadata is pruned under its exclusive guard. Active holders' liveness is read with a momentary shared hold.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="name">The resource: build, gpu or heavy.</param>
    /// <param name="now">The time the metadata of a process the OS cannot name is judged against.</param>
    /// <returns>The holders and the live waiters; an absent directory reads as an idle lease.</returns>
    public static LeaseState Inspect(string root, string name, DateTimeOffset now) {
        var directory = Path.Combine(path1: root, path2: name);
        var holders = new List<LeaseHolder>();

        foreach (var slot in SlotsOf(root: root, name: name)) {
            PruneReleased(directory: slot);
            if (ReadHolder(directory: slot) is not { Length: > 0 } holder) { continue; }
            holders.Add(item: new LeaseHolder(
                Alive: GuardHeld(directory: slot, holder: holder, now: now),
                Checkout: CheckoutOf(owner: holder, sidecar: Path.Combine(path1: slot, path2: CheckoutFile)),
                Exclusive: (HoldOf(owner: holder, slot: slot)?.Exclusive ?? false),
                Holder: holder[0],
                Lane: ((holder.Length == 5) ? holder[4] : DefaultLane(holder: holder[0])),
                Since: Stamped(lines: holder)
            ));
        }
        var queue = (directory + ".queue");
        var tickets = new List<LeaseTicket>();

        if (Directory.Exists(path: queue)) {
            foreach (var file in Directory.EnumerateFiles(path: queue).Order(comparer: StringComparer.Ordinal)) {
                if ((ReadLines(path: file) is not { } lines) || (ProcessGone(lines: lines, now: now) != false) || (lines.Length is not (4 or 5))) { continue; }
                var place = Admission(drop: false, now: now, rotation: (directory + ".rotation"), ticket: file, eligibleOnly: false);

                tickets.Add(item: new LeaseTicket(
                    Ahead: place.Ahead,
                    AdmissionBlocked: File.Exists(BlockedPath(file)),
                    Checkout: CheckoutOf(owner: lines, sidecar: TicketCheckoutPath(ticket: file)),
                    Holder: lines[0],
                    Id: Path.GetFileName(path: file).TrimStart(trimChar: '0'),
                    Lane: ((lines.Length == 5) ? lines[4] : DefaultLane(holder: lines[0])),
                    Lanes: place.Lanes,
                    Position: place.Position,
                    Since: Stamped(lines: lines)
                ));
            }
        }
        return new LeaseState(Holders: holders, Queue: tickets);
    }

    /// <summary>A live hold another process's host admission counts: a held gpu lease or heavy slot that host admission
    /// granted.</summary>
    /// <param name="Lease">The resource: gpu or heavy.</param>
    /// <param name="Holder">The holder name.</param>
    /// <param name="ProcessId">The holder's process id; the work the hold covers is that process and its descendants.</param>
    /// <param name="StartTicks">The holder process's UTC start ticks, which with <paramref name="ProcessId"/> identify it.</param>
    /// <param name="Device">Whether the work opens a GPU device.</param>
    /// <param name="Exclusive">Whether the hold runs alone in its lease.</param>
    public sealed record AdmittedHold(string Lease, string Holder, int ProcessId, long StartTicks, bool Device, bool Exclusive = false) {
        /// <summary>Gets what the hold's work is: a windowed World when it opens a device, else a heavy suite.</summary>
        public HostStartKind Kind => (Device ? HostStartKind.WindowedWorld : HostStartKind.HeavySuite);
    }
    /// <summary>Reads the root holds of the gpu and heavy leases whose guard a process holds now and which host admission
    /// granted. A child lease beneath a holder is left out: its work is inside its root holder's process tree, which the
    /// root hold already covers. Reading removes nothing.</summary>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="now">The time the metadata of a process the OS cannot name is judged against.</param>
    /// <returns>The holds, in lease and slot order.</returns>
    public static IReadOnlyList<AdmittedHold> AdmittedHolds(string root, DateTimeOffset now) {
        var holds = new List<AdmittedHold>();

        foreach (var name in new[] { "gpu", "heavy" }) {
            foreach (var slot in SlotsOf(root: root, name: name)) {
                if ((ReadHolder(directory: slot) is { Length: > 0 } holder) && (Identity(lines: holder) is { } identity) && (HoldOf(owner: holder, slot: slot) is { Admitted: true } hold) && GuardHeld(directory: slot, holder: holder, now: now)) {
                    holds.Add(item: new AdmittedHold(Device: hold.Device, Exclusive: hold.Exclusive, Holder: holder[0], Lease: name, ProcessId: identity.Pid, StartTicks: identity.Ticks));
                }
            }
        }
        return holds;
    }

    // A holder's hold is recorded beside it in `<slot>/hold` (its process id and start ticks, then `admitted` or `plain`,
    // `device` or `host`, and `exclusive` or `shared`), read only for the holder it names, like the checkout sidecar.
    private const string HoldFile = "hold";

    private static string HoldSidecar(Hold hold, string[] metadata) => Sidecar(metadata: metadata, values: [(hold.Admitted ? "admitted" : "plain"), (hold.Device ? "device" : "host"), (hold.Exclusive ? "exclusive" : "shared")]);
    private static Hold? HoldOf(string slot, string[] owner) =>
        ((Owned(owner: owner, sidecar: Path.Combine(path1: slot, path2: HoldFile)) is [var admitted, var device, var exclusive])
            ? new Hold(Admitted: (admitted == "admitted"), Device: (device == "device"), Exclusive: (exclusive == "exclusive"))
            : null);

    // The checkout is recorded beside the holder file and each ticket rather than as a metadata line, which keeps a holder or
    // ticket at four or five lines. A holder's checkout is `checkout` in the holder directory; a ticket's is a file of the
    // ticket's name under `<name>.checkouts`. Both hold the owner's process id, start ticks and checkout, and are read only
    // for the owner they name, so a file a crashed holder or waiter left is never read for the next one.
    private const string CheckoutFile = "checkout";

    /// <summary>The checkout a sidecar records, when the sidecar names the process the holder or ticket metadata names.</summary>
    private static string? CheckoutOf(string sidecar, string[] owner) => ((Owned(owner: owner, sidecar: sidecar) is [var checkout]) ? checkout : null);
    // The same exclusive guard used by acquisition proves there is no holder and prevents a replacement racing
    // cleanup. Never unlink the guard itself, nor infer death from metadata age or a process inventory.
    private static void PruneReleased(string directory) {
        if (!Directory.Exists(path: directory)) { return; }
        try {
            using var held = FileLock.TryAcquire(path: (directory + ".guard"));

            if (held is not null) { ConfinedDirectory.RemoveTree(path: directory); }
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) { }
    }
    private static string TicketCheckoutPath(string ticket) {
        var queue = Path.GetDirectoryName(path: ticket)!;

        return Path.Combine(path1: (queue[..^".queue".Length] + ".checkouts"), path2: Path.GetFileName(path: ticket));
    }
    /// <summary>Records a ticket's checkout, and drops sidecars whose ticket is gone.</summary>
    private static void RecordTicketCheckout(string ticket, string[] metadata, string checkout) {
        var path = TicketCheckoutPath(ticket: ticket);
        var directory = Path.GetDirectoryName(path: path)!;
        var queue = Path.GetDirectoryName(path: ticket)!;

        try {
            Directory.CreateDirectory(path: directory);
            AtomicFile.WriteAllText(path: path, contents: Sidecar(metadata: metadata, values: checkout));
            foreach (var sidecar in Directory.EnumerateFiles(path: directory)) {
                if ((Path.GetExtension(path: sidecar).Length == 0) && !File.Exists(path: Path.Combine(path1: queue, path2: Path.GetFileName(path: sidecar)))) {
                    _ = FileRemoval.TryDelete(path: sidecar);
                }
            }
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    /// <summary>The lane a holder works for when none is named: the first word of its name.</summary>
    private static string DefaultLane(string holder) => holder.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ((char[]?)null))[0];
    /// <summary>The metadata a holder file and a ticket share: holder, UTC time, process id and process start ticks, then the lane
    /// only when it is not the holder's first word.</summary>
    private static string[] Metadata(string holder, string lane, TimeProvider clock) {
        string[] lines = [
            holder,
            clock.GetUtcNow().ToString(format: "O", formatProvider: CultureInfo.InvariantCulture),
            Environment.ProcessId.ToString(provider: CultureInfo.InvariantCulture),
            ProcessInspection.StartTicks(processId: Environment.ProcessId).ToString(provider: CultureInfo.InvariantCulture),
        ];

        return ((lane == DefaultLane(holder: holder)) ? lines : [.. lines, lane]);
    }
    /// <summary>Takes the next ticket in a queue directory: a file named by a zero-padded sequence, holding the same lines as a holder.</summary>
    private static string Enqueue(string queue, string holder, string lane, string checkout, TimeProvider clock) {
        Directory.CreateDirectory(path: queue);
        var lines = Metadata(clock: clock, holder: holder, lane: lane);
        var floor = 1L;
        var denied = 0;

        while (true) {
            var next = floor;

            foreach (var file in Directory.EnumerateFiles(path: queue)) {
                if (long.TryParse(s: Path.GetFileName(path: file), provider: CultureInfo.InvariantCulture, result: out var sequence) && (sequence >= next)) { next = (sequence + 1); }
            }
            var path = Path.Combine(path1: queue, path2: next.ToString(format: "D12", provider: CultureInfo.InvariantCulture));

            try {
                // CreateNew is the atomic claim: a racing newcomer that computed the same sequence fails here and recomputes.
                using (var stream = new FileStream(access: FileAccess.Write, mode: FileMode.CreateNew, path: path, share: FileShare.ReadWrite | FileShare.Delete))
                using (var writer = new StreamWriter(stream: stream)) {
                    foreach (var line in lines) { writer.WriteLine(value: line); }
                }
                RecordTicketCheckout(checkout: checkout, metadata: lines, ticket: path);
                return path;
            } catch (IOException) when (File.Exists(path: path)) { }
            // Windows refuses a name whose deleted file is still held open elsewhere, and the listing may not show it:
            // take the next sequence, and give up only when the directory itself refuses.
            catch (UnauthorizedAccessException) when ((++denied <= 64)) { floor = (next + 1); }
        }
    }

    /// <summary>Where a ticket stands in the admission order: tickets ahead, its lane's turn among the queued lanes, and how many lanes are queued.</summary>
    private readonly record struct Place(int Ahead, int Position, int Lanes);

    /// <summary>
    /// Replays the admission order over the live tickets, skipping each whose process is gone and deleting its file only when
    /// <c>drop</c> is set, so a read-only inspection leaves the queue as it found it. Each round admits the oldest
    /// ticket of the lane served least recently, then counts that lane as the most recently served; a ticket whose lane is
    /// not yet readable is a lane of its own that has never been served.
    /// </summary>
    private static Place Admission(string ticket, string rotation, DateTimeOffset now, bool drop = true, bool eligibleOnly = true) {
        var mine = Path.GetFileName(path: ticket);
        var queues = new Dictionary<string, Queue<string>>(comparer: StringComparer.Ordinal);
        var live = 0;
        string? mineLane = null;

        foreach (var file in Directory.EnumerateFiles(path: Path.GetDirectoryName(path: ticket)!).Order(comparer: StringComparer.Ordinal)) {
            var id = Path.GetFileName(path: file);
            var lines = ReadLines(path: file);
            var recognized = false;

            // Vanished, being written, or deleted but still held open (Windows answers access denied): a ticket we cannot
            // read yet is counted, never skipped.
            if ((lines is null) && !File.Exists(path: file)) { continue; }
            if (lines is not null) {
                var exited = ProcessGone(lines: lines, now: now);

                recognized = (exited is not null);
                // A ticket whose metadata never became recognizable (its writer died mid-write) is dropped once it is old.
                if (exited ?? ((DateTime.UtcNow - File.GetLastWriteTimeUtc(path: file)) > TimeSpan.FromSeconds(seconds: 10))) {
                    if (!drop) { continue; }
                    // A ticket the OS will not let go of yet (Windows holds a deleted file open elsewhere) stays counted.
                    if (FileRemoval.TryDelete(path: file)) {
                        Leave(ticket: file);
                        continue;
                    }
                }
            }
            if (eligibleOnly && File.Exists(path: BlockedPath(file))) { continue; }
            var key = (recognized ? ("lane:" + ((lines!.Length == 5) ? lines[4] : DefaultLane(holder: lines[0]))) : ("ticket:" + id));

            if (!queues.TryGetValue(key: key, value: out var queue)) { queues[key] = queue = new Queue<string>(); }
            queue.Enqueue(item: id);
            live++;
            if (id == mine) { mineLane = key; }
        }
        if (mineLane is null) { return new Place(Ahead: live, Lanes: queues.Count, Position: queues.Count); }
        var served = queues.Keys.ToDictionary(keySelector: key => key, elementSelector: key => (key.StartsWith(comparisonType: StringComparison.Ordinal, value: "lane:") ? Served(path: LanePath(lane: key[5..], rotation: rotation)) : 0L), comparer: StringComparer.Ordinal);
        var next = (served.Values.DefaultIfEmpty().Max() + 1);
        var ahead = 0;
        var lanes = queues.Count;
        var position = 0;

        for (var round = 0; ; round++) {
            var order = queues.Keys.OrderBy(keySelector: key => served[key]).ThenBy(keySelector: key => queues[key].Peek(), comparer: StringComparer.Ordinal).ToList();

            if (round == 0) { position = (order.IndexOf(item: mineLane) + 1); }
            var turn = order[0];

            if (queues[turn].Peek() == mine) { return new Place(Ahead: ahead, Lanes: lanes, Position: position); }
            ahead++;
            queues[turn].Dequeue();
            served[turn] = next++;
            if (queues[turn].Count == 0) { queues.Remove(key: turn); }
        }
    }
    private static string LanePath(string lane, string rotation) => Path.Combine(path1: rotation, path2: IdentityKeyBuilder.HexOfText(text: lane));
    /// <summary>Reads a lane's serial: the order in which it last held the lease; zero when it never has.</summary>
    private static long Served(string path) {
        try { return (long.TryParse(s: ReadLines(path: path)?.FirstOrDefault(), provider: CultureInfo.InvariantCulture, result: out var serial) ? serial : 0); } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) { return 0; }
    }
    /// <summary>Gives a lane that has no serial yet the highest serial any lane has had, as it first queues, so a lane that has
    /// never held the lease ranks by when it arrived instead of ahead of every lane that has waited: it still ranks behind
    /// each lane served longer ago, and ties with the lane served last, which the older ticket wins. The serial is created
    /// whole and never replaces one a holder has written.</summary>
    private static void Stamp(string rotation, string lane) {
        var path = LanePath(lane: lane, rotation: rotation);

        try {
            if (File.Exists(path: path)) { return; }
            Directory.CreateDirectory(path: rotation);
            var serial = Directory.EnumerateFiles(path: rotation).Where(predicate: static file => !AtomicFile.IsTemporary(path: file)).Select(selector: Served).DefaultIfEmpty().Max();

            using var pending = AtomicFile.StageAllText(path: path, contents: serial.ToString(provider: CultureInfo.InvariantCulture));

            pending.Commit(overwrite: false);
        } catch (Exception error) when ((error is IOException or UnauthorizedAccessException)) {
            // A holder wrote this lane's serial first, or the directory refuses: the lane ranks as it did.
        }
    }
    /// <summary>Records that a lane holds the lease now, as the highest serial any lane has had. Only the guard's owner writes.</summary>
    private static void Serve(string rotation, string lane) {
        try {
            Directory.CreateDirectory(path: rotation);
            var next = (Directory.EnumerateFiles(path: rotation).Where(predicate: static file => !AtomicFile.IsTemporary(path: file)).Select(selector: Served).DefaultIfEmpty().Max() + 1);
            var path = LanePath(lane: lane, rotation: rotation);

            // Replaced whole, so a waiter reading the serial never sees it half written.
            AtomicFile.WriteAllText(path: path, contents: next.ToString(provider: CultureInfo.InvariantCulture));
        } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
    private static void Leave(string? ticket) {
        if (ticket is null) { return; }
        _ = FileRemoval.TryDelete(path: ticket);
        _ = FileRemoval.TryDelete(path: TicketCheckoutPath(ticket: ticket));
        _ = FileRemoval.TryDelete(path: BlockedPath(ticket));
    }
    private static string BlockedPath(string ticket) => Path.Combine(Path.GetDirectoryName(ticket) + ".blocked", Path.GetFileName(ticket));
    private static void Block(string ticket) {
        Directory.CreateDirectory(path: Path.GetDirectoryName(BlockedPath(ticket))!);
        File.WriteAllText(path: BlockedPath(ticket), contents: string.Empty);
    }
    /// <summary>Names the lane a checkout's own runs take the lease for: its directory name, one lane per worktree.</summary>
    /// <param name="checkout">The working checkout.</param>
    /// <returns>The checkout directory's name, or <c>checkout</c> for a root directory.</returns>
    public static string LaneOf(string checkout) {
        var name = Path.GetFileName(path: Path.TrimEndingDirectorySeparator(path: Path.GetFullPath(path: checkout))).Trim();

        return ((name.Length == 0) ? "checkout" : name);
    }
    /// <summary>Resolves the shared lease directory through the worktree's common Git directory.</summary>
    /// <param name="checkout">The working checkout.</param>
    /// <param name="cancellationToken">Cancels Git discovery.</param>
    /// <returns>The main checkout's lease directory.</returns>
    public static Task<string> RootAsync(string checkout, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CliGit.TryResolveMainCheckout(mainCheckout: out var mainCheckout, repository: checkout)) { throw new InvalidOperationException(message: $"git names no common directory for {checkout}."); }
        return Task.FromResult(result: Path.Combine(path1: mainCheckout, path2: DirectoryUnderCheckout));
    }

    /// <summary>
    /// The single grant door, entered only under <see cref="AdmissionGuard"/>. It agrees on the protocol, decides the route
    /// (<see cref="Decide"/>), moves the waiter's ticket into that route's queue, and grants when the route allows it: a root
    /// acquisition never while a quiet reservation is queued or held, a nested or quiet one whatever quiet holds; every route
    /// but a quiet reservation's drains in rotation order; and only to the process that takes the exclusive guard. Every check
    /// is made again on every pass, under the same lock as the grant it decides.
    /// </summary>
    private static Pass TryAcquire(Request request, Ticket? ticket, bool ready) {
        AgreeOnProtocol(checkout: request.Checkout, root: request.Root);
        var now = request.Clock.GetUtcNow();

        var (route, directory) = Decide(now: now, request: request);
        var queue = (directory + ".queue");
        var rotation = (directory + ".rotation");

        if ((ticket is null) || (ticket.Queue != queue) || !File.Exists(path: ticket.Path)) {
            Leave(ticket: ticket?.Path);
            Stamp(lane: request.Lane, rotation: rotation);
            ticket = new Ticket(Path: Enqueue(checkout: request.Checkout, clock: request.Clock, holder: request.Holder, lane: request.Lane, queue: queue), Queue: queue);
        }
        if (ready) {
            if (File.Exists(path: BlockedPath(ticket.Path))) { File.Delete(path: BlockedPath(ticket.Path)); }
        }
        else { Block(ticket.Path); }
        // Admission rotates between lanes: the lease goes to the oldest ticket of the lane served least recently, and within a
        // lane first come, first served.
        var place = Admission(now: now, rotation: rotation, ticket: ticket.Path);
        // A nested lease is one slot beside its parent's; a root or quiet one has every slot of its lease.
        var slots = ((route == Route.Nested) ? [directory] : SlotsOf(root: request.Root, name: request.Name).ToArray());
        var held = slots.Select(selector: slot => (Slot: slot, Holder: ReadHolder(directory: slot))).Where(predicate: entry => (entry.Holder is { Length: > 0 } holder) && GuardHeld(directory: entry.Slot, holder: holder, now: now)).ToArray();
        var waiting = new Pass(Directory: directory, HeldBy: ((held.Length == 0) ? null : string.Join(separator: ", ", values: held.Select(selector: static entry => entry.Holder![0]))), Lease: null, Measurement: false, Place: place, Ticket: ticket);

        if (!ready) { return waiting; }
        if ((route == Route.Root) && QuietPending(now: now, root: request.Root)) { return (waiting with { Measurement = true }); }
        if ((place.Ahead > 0) && (request.Quiet is null)) { return waiting; }
        // In a lease that shares its slots, an exclusive hold (the quiet window's drain included) waits for every slot to
        // empty and takes the first; a shared hold waits while an exclusive one runs. The grant is still made only under the
        // admission lock, so no shared grant slips between an exclusive one's check and its hold.
        var exclusive = (request.Hold.Exclusive || (route == Route.Quiet));

        if ((slots.Length > 1) && (exclusive ? (held.Length > 0) : held.Any(predicate: entry => (HoldOf(owner: entry.Holder!, slot: entry.Slot)?.Exclusive ?? true)))) { return waiting; }
        foreach (var slot in (exclusive ? slots.Take(count: 1) : slots)) {
            // Keep the guard inode: unlinking it lets two processes lock different files at the same path.
            if (FileLock.TryAcquire(path: (slot + ".guard")) is not { } gate) { continue; }
            try {
                // The exclusive guard is the ownership proof. Leftover metadata can name a still-live adapter
                // whose World exited while a reader delayed cleanup; it must not strand the released lease.
                Directory.CreateDirectory(path: slot);
                try {
                    var metadata = Metadata(clock: request.Clock, holder: request.Holder, lane: request.Lane);

                    // The sidecars land first, so a reader that sees the new holder sees its checkout and hold.
                    WriteMetadata(path: Path.Combine(path1: slot, path2: CheckoutFile), contents: Sidecar(metadata: metadata, values: request.Checkout));
                    WriteMetadata(path: Path.Combine(path1: slot, path2: HoldFile), contents: HoldSidecar(hold: (request.Hold with { Exclusive = exclusive }), metadata: metadata));
                    WriteMetadata(path: Path.Combine(path1: slot, path2: HolderFile), contents: string.Concat(values: metadata.Select(selector: static line => (line + "\n"))));
                    return (waiting with { Lease = new CliLease(directory: slot, gate: gate) });
                } catch {
                    try { ConfinedDirectory.RemoveTree(path: slot); } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) { }
                    throw;
                }
            } catch {
                gate.Dispose();
                throw;
            }
        }
        return waiting;
    }
    /// <summary>Publishes diagnostic metadata while holding the exclusive guard. A reader that denies deletion of an
    /// old metadata file must not keep the released guard: overwrite that file in place when replacement is refused.
    /// Such a reader can observe incomplete metadata, which is not authority; the guard alone excludes holders.</summary>
    private static void WriteMetadata(string path, string contents) {
        try {
            AtomicFile.WriteAllText(contents: contents, path: path);
        } catch (IOException) when (File.Exists(path: path)) {
            File.WriteAllText(contents: contents, path: path);
        }
    }
    /// <summary>Releases the exclusive guard, attempting to remove metadata whose deletion a reader may delay.</summary>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        for (var index = (m_children.Count - 1); (index >= 0); index--) { m_children[index].Dispose(); }
        try { ConfinedDirectory.RemoveTree(path: m_directory); } catch (Exception error) when ((error is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) { } finally { m_gate.Dispose(); }
    }
}
