using System.Runtime.InteropServices;

namespace Puck.Abstractions.Jobs;

/// <summary>What a thread does, by how soon the frame needs it: the one scheduling statement every Puck thread makes, which
/// <see cref="HostThreads"/> carries to the host's own scheduler. Classes are ordered from most to least urgent.</summary>
public enum HostThreadClass {
    /// <summary>A thread the presented frame waits on directly: the window pump that produces and presents.</summary>
    Frame,
    /// <summary>A thread whose work the frame or a tick forks and joins within the frame (the job pool's workers and the
    /// lanes it waits on), or that steps the authority's simulation.</summary>
    Forked,
    /// <summary>An ordinary thread with no urgency of its own: input readers, device pumps, watches.</summary>
    Normal,
    /// <summary>A hosted machine's core: it keeps its own clock against wall time, yields to the frame and its forks, and
    /// shares the processors evenly with <see cref="Background"/> work, since a bake standing below the machines loses
    /// them and takes more than twice as long cold.</summary>
    Machine,
    /// <summary>Work that only needs to finish eventually, which the frame never waits on: mesh bakes, decodes, loads,
    /// warming code ahead of its first call. It is the lowest class a thread that runs managed code takes: every
    /// garbage collection waits for each such thread to reach a safe point, and one the machine's other work keeps from
    /// running holds the whole process's pause, so no class sits below it.</summary>
    Background,
}

/// <summary>Starts threads in a <see cref="HostThreadClass"/> on the host's own scheduler. On Windows the class is the
/// thread's priority; on Linux, where .NET applies no thread priority, the thread sets its own nice value and policy as it
/// starts: <c>SCHED_BATCH</c> at nice 10 for <see cref="HostThreadClass.Background"/>, nice 10 for
/// <see cref="HostThreadClass.Machine"/>, and the default for the rest. Only lowering is ever asked of the host, which needs no privilege, so the frame keeps its lead by everything else
/// standing back rather than by its own raise. A waiter may lend a lowered thread its own priority while the thread runs
/// the waiter's work (<see cref="Reprioritize"/>), which raises it no higher than the waiter already stands.</summary>
public static partial class HostThreads {
    private const int SchedBatch = 3;
    private const int PrioProcess = 0;

    /// <summary>Creates an unstarted thread that runs in a class.</summary>
    /// <param name="start">The thread's work.</param>
    /// <param name="name">The thread's name, as debuggers and the host's thread lists show it.</param>
    /// <param name="threadClass">What the thread does, by how soon the frame needs it.</param>
    /// <param name="isBackground">Whether the thread keeps the process alive: <see langword="true"/> lets the process end
    /// while it runs.</param>
    /// <param name="stackBytes">The bytes of address space the thread's stack reserves, or zero for the process's
    /// default; the host commits only the pages the thread touches.</param>
    /// <returns>The thread, not yet started.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="start"/> or <paramref name="name"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stackBytes"/> is negative.</exception>
    public static Thread Create(ThreadStart start, string name, HostThreadClass threadClass, bool isBackground = true, int stackBytes = 0) {
        ArgumentNullException.ThrowIfNull(argument: start);
        ArgumentNullException.ThrowIfNull(argument: name);

        var thread = new Thread(maxStackSize: stackBytes, start: () => {
            ApplyToCurrent(threadClass: threadClass);
            // The runtime's events name a thread by its operating-system id; the registry names it back (CollectorWatch).
            Puck.Abstractions.Counting.RuntimeEvents.NameCurrentThread(name: name);
            start();
        }) {
            IsBackground = isBackground,
            Name = name,
        };

        // On Linux the runtime applies a managed priority from the starting thread after the new one runs, through a
        // policy write that would undo the policy the thread set for itself, so the class there is the thread's alone.
        if (!OperatingSystem.IsLinux()) { thread.Priority = PriorityOf(threadClass: threadClass); }
        return thread;
    }

    /// <summary>Creates and starts a thread that runs in a class.</summary>
    /// <param name="start">The thread's work.</param>
    /// <param name="name">The thread's name, as debuggers and the host's thread lists show it.</param>
    /// <param name="threadClass">What the thread does, by how soon the frame needs it.</param>
    /// <param name="isBackground">Whether the thread keeps the process alive.</param>
    /// <returns>The started thread.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="start"/> or <paramref name="name"/> is
    /// <see langword="null"/>.</exception>
    public static Thread Start(ThreadStart start, string name, HostThreadClass threadClass, bool isBackground = true) {
        var thread = Create(start: start, name: name, threadClass: threadClass, isBackground: isBackground);

        thread.Start();
        return thread;
    }

    /// <summary>Returns the .NET priority a class maps to, which Windows applies.</summary>
    /// <param name="threadClass">The class.</param>
    /// <returns>The priority.</returns>
    public static ThreadPriority PriorityOf(HostThreadClass threadClass) => threadClass switch {
        HostThreadClass.Frame => ThreadPriority.Highest,
        HostThreadClass.Forked => ThreadPriority.AboveNormal,
        HostThreadClass.Machine or HostThreadClass.Background => ThreadPriority.BelowNormal,
        _ => ThreadPriority.Normal,
    };

    /// <summary>Runs a started thread at <paramref name="priority"/> where its priority carries its class (every host but
    /// Linux): a waiter's priority lent to a thread of a lower class while it runs the waiter's work, or the thread's own
    /// class's priority again once the loan ends. A waiter blocked on a thread of a lower class otherwise stands behind
    /// every thread between the two, and where the processors are busy the lower thread does not run at all. On Linux,
    /// where a thread's class is its own nice value and raising it back takes privilege, it does nothing; the kernel's
    /// fair share keeps a niced thread running there. A thread that has exited is left as it is.</summary>
    /// <param name="thread">The started thread.</param>
    /// <param name="priority">The priority it runs at from now on.</param>
    /// <exception cref="ArgumentNullException"><paramref name="thread"/> is <see langword="null"/>.</exception>
    public static void Reprioritize(Thread thread, ThreadPriority priority) {
        ArgumentNullException.ThrowIfNull(argument: thread);

        if (OperatingSystem.IsLinux()) { return; }
        try {
            thread.Priority = priority;
        } catch (ThreadStateException) {
            // The thread exited after its owner read it: nothing is left to run at the priority.
        }
    }

    /// <summary>Puts the calling thread in a class on Linux, where the thread's own nice value and policy carry it; on
    /// another host it does nothing, since the thread's priority already does. A host that refuses the change leaves the
    /// thread as it was.</summary>
    /// <param name="threadClass">The class.</param>
    public static void ApplyToCurrent(HostThreadClass threadClass) {
        if (!OperatingSystem.IsLinux()) { return; }

        var (policy, nice) = threadClass switch {
            HostThreadClass.Background => (SchedBatch, 10),
            HostThreadClass.Machine => (-1, 10),
            _ => (-1, 0),
        };
        var parameter = 0;

        // A pid and a `who` of zero name the calling thread: the kernel schedules threads, not processes.
        if (policy >= 0) { _ = SchedSetScheduler(pid: 0, policy: policy, parameter: ref parameter); }
        if (nice > 0) { _ = SetPriority(which: PrioProcess, who: 0, priority: nice); }
    }

    [LibraryImport("libc", EntryPoint = "sched_setscheduler", SetLastError = true)]
    private static partial int SchedSetScheduler(int pid, int policy, ref int parameter);
    [LibraryImport("libc", EntryPoint = "setpriority", SetLastError = true)]
    private static partial int SetPriority(int which, uint who, int priority);
}
