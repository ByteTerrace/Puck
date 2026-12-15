using System.Diagnostics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Waiting;

namespace Puck.SdfVm;

public sealed partial class SdfGpuWork {
    private bool m_unregistered;

    /// <summary>One recording thread's withheld uploads for a frame. Every member can advance
    /// on any fence, client wake or retry deadline during the same <see cref="DriveSlice"/>.
    /// Keep the batch across frames so the next member still leads when a slice ends early.</summary>
    public sealed class DriveBatch {
        private readonly List<SdfGpuWork> m_held = [];
        private int m_next;
        internal bool Gathering { get; private set; }

        /// <summary>Starts a frame. A frame interrupted before its drive leaves no work in this one.</summary>
        public void Begin() {
            m_held.Clear();
            Gathering = true;
        }

        /// <summary>Adds a withheld frame after its upload has been submitted on the recording thread.</summary>
        public void Add(SdfWorldTables tables) {
            ArgumentNullException.ThrowIfNull(tables);
            if (!Gathering) { throw new InvalidOperationException("A drive requires an open frame."); }
            var work = tables.GpuWork;
            if (m_held.Contains(work)) { return; }
            work.Enter(tables, driven: true);
            m_held.Add(work);
        }

        /// <summary>Drives the withheld services once the frame's uploads are submitted.
        /// A service failure remains local to that residency. A device loss reaches the host.</summary>
        public void Run() {
            Gathering = false;
            try { DriveAll(CollectionsMarshal.AsSpan(m_held), ref m_next, shared: true); }
            finally { m_held.Clear(); }
        }
    }

    // HostWaits.Serve gives all services on the recording thread the same event. A wake is
    // consumed once, so offer every held service a step before sleeping on that event again.
    private static void DriveAll(ReadOnlySpan<SdfGpuWork> held, ref int next, bool shared) {
        if (held.IsEmpty) { return; }
        var clock = held[0].m_time;
        var started = clock.GetTimestamp();
        foreach (var work in held) { work.m_drives++; }
        if (next >= held.Length) { next = 0; }

        while (true) {
            var first = next;
            for (var i = 0; i < held.Length; i++) {
                var remaining = DriveSlice - clock.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) { return; }
                var work = held[next];
                if (++next == held.Length) { next = 0; }
                if (!work.Driving || work.m_tables is not { } tables) { continue; }
                var stepped = Stopwatch.GetTimestamp();
                try { _ = work.Step(tables, remaining); }
                catch (Exception error) {
                    work.Fault(error);
                    if (!shared || error is DeviceLostException) { throw; }
                }
                work.m_driveStepTicks += Stopwatch.GetTimestamp() - stepped;
            }
            // Rotate even when the entire round fit. A busy head cannot keep taking every
            // first turn while another residency waits on geometry packets of its own.
            if (++next == held.Length) { next = 0; }

            // Flush all deferred submissions before any wait. One fence can split the
            // whole device batch. A different queue still needs its own hand-off.
            SdfGpuWork? waiting = null;
            SdfGpuWork? flying = null;
            SdfGpuWork? retry = null;
            TimeSpan? due = null;
            for (var i = 0; i < held.Length; i++) {
                var work = held[(first + i) % held.Length];
                if (!work.Driving || work.m_clients.Count == 0 || work.m_tables is not { BindsBackgroundWork: true }) { continue; }
                try {
                    if (work.HandOff()) { flying ??= work; }
                    waiting ??= work;
                    if (work.UntilDue() is { } delay && (due is null || delay < due)) {
                        due = delay;
                        retry = work;
                    }
                } catch (Exception error) {
                    work.Fault(error);
                    if (!shared || error is DeviceLostException) { throw; }
                }
            }
            var left = DriveSlice - clock.GetElapsedTime(started);
            if (waiting is null || left <= TimeSpan.Zero) { return; }
            if (due <= TimeSpan.Zero) { continue; }
            var dueFirst = due < left;
            var deadline = WaitDeadline.In(dueFirst ? due!.Value : left);
            var before = Stopwatch.GetTimestamp();
            var outcome = HostWaits.Wait(waiting.m_service!.Signal, ServiceReason, deadline);
            // The recording thread waited once. Charge the elapsed time only once too.
            if (flying is null) { waiting.m_driveIdleTicks += Stopwatch.GetTimestamp() - before; }
            else { flying.m_driveFenceTicks += Stopwatch.GetTimestamp() - before; }
            if (outcome != WaitOutcome.Completed && (!dueFirst || retry!.UntilDue() > TimeSpan.Zero)) { return; }
        }
    }

    // A later pump may have returned a member to presented-frame budgets or retirement
    // may have taken its tables out of service before the collected drive begins.
    private bool Driving => m_driven && !m_faulted && !m_disposed && !Volatile.Read(ref m_unregistered);
}
