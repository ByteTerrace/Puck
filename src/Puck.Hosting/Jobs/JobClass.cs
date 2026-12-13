namespace Puck.Hosting.Jobs;

/// <summary>
/// The class a <see cref="JobPool"/> fork or background job runs at, in strict order: a worker that finishes a partition
/// or a unit takes its next from the highest class with work left, so one class's work preempts another's at the next
/// partition or unit boundary, never inside one. <see cref="Frame"/> and <see cref="Tick"/> are the foreground: forks
/// their owner joins within the frame or the tick. <see cref="Bake"/> and <see cref="Lighting"/> are the background:
/// resumable jobs (<see cref="BackgroundJob"/>) queued under an owner (<see cref="JobOwner"/>) and run one bounded unit at
/// a time, and the forks those jobs open. Within a foreground class a worker takes from the fork opened last, so a fork
/// nested in a running partition (a parallel wave's tick forking its population) is served before the wave's remaining
/// partitions; within a background class it takes a running job's fork partitions before it starts another job's unit.
/// </summary>
public enum JobClass {
    /// <summary>The frame's own parallel work, forked and joined by the frame thread inside produce: the pose pack,
    /// and later view recording.</summary>
    Frame = 0,
    /// <summary>The simulation tick's partitions, forked and joined by the thread that steps an authority.</summary>
    Tick = 1,
    /// <summary>Background work the frame shows when it lands: the mesh bake's stages, kernel-tree compiles, shader
    /// pipeline builds, the composition build.</summary>
    Bake = 2,
    /// <summary>Background work behind every bake: the irradiance volume's CPU work, response preparation, the reflow
    /// preview.</summary>
    Lighting = 3,
}

/// <summary>Reads a <see cref="JobClass"/>.</summary>
public static class JobClasses {
    /// <summary>Gets whether a class is background work: queued jobs run one bounded unit at a time, capped while the frame
    /// thread works (<see cref="JobPool.BeginFrameWork"/>), and never waited on by the frame.</summary>
    /// <param name="jobClass">The class.</param>
    /// <returns><see langword="true"/> for <see cref="JobClass.Bake"/> and <see cref="JobClass.Lighting"/>.</returns>
    public static bool IsBackground(this JobClass jobClass) => (jobClass >= JobClass.Bake);
}
