using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;

namespace Puck.Hosting.Jobs;

// Resumable work from below the host (IBackgroundJobs.Submit) as a job of its class's shared owner: each unit runs one
// unit of the work, and the job is the work's ticket. A unit that throws ends the work with its exception, which the
// ticket carries, so nothing is left for the pool to report. Its settlement sets the signal a reclaim waits on.
internal sealed class WorkJob(IBackgroundWork work) : BackgroundJob, IBackgroundTicket {
    private static readonly WaitReason ReclaimWait = new(Subsystem: "jobs", WaitsFor: "a reclaimed job's unit to return");

    // Set as the job settles; never disposed, since a thread that has not asked for its wait handle holds no kernel object.
    private readonly ManualResetEventSlim m_settled = new(initialState: false, spinCount: 0);
    private Exception? m_fault;

    bool IBackgroundTicket.IsSettled => m_settled.IsSet;
    Exception? IBackgroundTicket.Fault => (m_settled.IsSet ? Volatile.Read(location: ref m_fault) : null);

    public void Reclaim() {
        Cancel();
        if (!m_settled.IsSet) {
            HostWaits.Settle(reason: in ReclaimWait, signal: m_settled, source: "Puck.Hosting");
        }
    }

    protected internal override JobStep RunUnit(JobUnit unit) {
        try {
            return (work.RunUnit(unit: new BackgroundUnit(boundTicks: JobPool.UnitBoundTicks, started: unit.Started, ticket: this)) ? JobStep.Done : JobStep.Continue);
        } catch (Exception exception) {
            Volatile.Write(location: ref m_fault, value: exception);
            return JobStep.Done;
        }
    }
    protected internal override void OnSettled() => m_settled.Set();
}
