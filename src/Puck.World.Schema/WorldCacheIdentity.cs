namespace Puck.World;

/// <summary>Reviewed hidden dependencies for world derivations that use the compile store and boot counters: the
/// composition's, the chunks' and the compiler's walks all reach the store's retention, its writer's admission and its
/// evaluation sets, so one list serves them.</summary>
public static class WorldCacheIdentity {
    /// <summary>Gets dependencies that only maintain the compile store, admit its writer's work, or count boot work.</summary>
    public static IReadOnlyDictionary<string, string> Members { get; } = Build();

    private static IReadOnlyDictionary<string, string> Build() {
        var members = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(Retention, "Cache retention inventories entries and evicts them. A miss derives the same bytes.");
        members.Add("Puck.Abstractions!Puck.Abstractions.Counting.*", "Boot counters record work and expose the counts to readers.");
        Add("""
Puck.Abstractions!Puck.Abstractions.AmbientScope`1..ctor`0(System.Threading.AsyncLocal`1<!0>,!0)Void instance
Puck.Abstractions!Puck.Abstractions.AmbientScope`1.Enter`0(System.Threading.AsyncLocal`1<!0>,!0)Puck.Abstractions.AmbientScope`1<!0>
""", "Validation workers attribute counters to the caller's ledger. The choice of ledger cannot change the product.");
        Add(WriterAdmission, "The writer measures memory, admits work, and returns spare allocator pages.");
        Add(EvaluationSets, "Set holds and eviction change which completed evaluation files can be found.");
        return members;

        void Add(string names, string reason) {
            foreach (var name in names.Split('\n')) { members.Add(name, reason); }
        }
    }

    private const string Retention = """
Puck.Abstractions!Puck.Abstractions.CacheBound
Puck.Abstractions!Puck.Abstractions.CacheEntry
Puck.Abstractions!Puck.Abstractions.CacheRetentionResult
Puck.Confinement!Puck.Confinement.AtomicFile.IsAbandoned`0(String)Boolean
Puck.Confinement!Puck.Confinement.AtomicFile/WriterClaim.IsRunning`0(Int32,Int64)Boolean
Puck.Confinement!Puck.Confinement.ConfinedDirectory.Child`0(String,Boolean)Puck.Confinement.ConfinedDirectory instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.DeleteFile`0(String)Boolean instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.Descend`0(String,Boolean)Puck.Confinement.ConfinedDirectory instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.OpenDirectory`0(Microsoft.Win32.SafeHandles.SafeFileHandle,String,Boolean)Microsoft.Win32.SafeHandles.SafeFileHandle
Puck.Confinement!Puck.Confinement.ConfinedDirectory.SplitRelative`0(String)String[]
Puck.Confinement!Puck.Confinement.ConfinedDirectory.Walk`0()System.Collections.Generic.IEnumerable`1<Puck.Confinement.ConfinedTreeEntry> instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.get_LastWriteTimeUtc`0()System.DateTime instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk [layout]
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk..ctor`0(Int32)Void instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.<>m__Finally1`0()Void instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.MoveNext`0()Boolean instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.System.Collections.Generic.IEnumerable<Puck.Confinement.ConfinedTreeEntry>.GetEnumerator`0()System.Collections.Generic.IEnumerator`1<Puck.Confinement.ConfinedTreeEntry> instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.System.Collections.Generic.IEnumerator<Puck.Confinement.ConfinedTreeEntry>.get_Current`0()Puck.Confinement.ConfinedTreeEntry instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.System.Collections.IEnumerable.GetEnumerator`0()System.Collections.IEnumerator instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.System.Collections.IEnumerator.Reset`0()Void instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.System.Collections.IEnumerator.get_Current`0()Object instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/<Walk>d__Walk.System.IDisposable.Dispose`0()Void instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory/Windows.LastWriteTimeUtc`0(Microsoft.Win32.SafeHandles.SafeFileHandle)System.DateTime
Puck.Confinement!Puck.Confinement.ConfinedEntry.get_Kind`0()Puck.Confinement.ConfinedEntryKind instance
Puck.Confinement!Puck.Confinement.ConfinedEntry.get_LastWriteTimeUtc`0()System.DateTime instance
Puck.Confinement!Puck.Confinement.ConfinedEntry.get_Length`0()Int64 instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry [layout]
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry..ctor`0(String,Puck.Confinement.ConfinedEntry,Puck.Confinement.ConfinedDirectory)Void instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry.get_Directory`0()Puck.Confinement.ConfinedDirectory instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry.get_Entry`0()Puck.Confinement.ConfinedEntry instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry.get_Path`0()String instance
""";

    private const string WriterAdmission = """
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemoryReading
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemorySegment
Puck.Abstractions!Puck.Abstractions.Gpu.GpuSegmentReading
Puck.Abstractions!Puck.Abstractions.Memory.AllocatorStatistics
Puck.Abstractions!Puck.Abstractions.Memory.IAllocatorStatistics [layout]
Puck.Abstractions!Puck.Abstractions.Memory.IAllocatorStatistics.ReadStatistics`0()Puck.Abstractions.Memory.AllocatorStatistics instance
Puck.Abstractions!Puck.Abstractions.Memory.IAllocatorStatistics.ReturnThreadPages`0(Boolean)Void instance
Puck.Abstractions!Puck.Abstractions.Memory.PhysicalMemory [layout]
Puck.Abstractions!Puck.Abstractions.Memory.RentedArrays.Rent`1(Int32)!!0[]
Puck.Hosting!<PrivateImplementationDetails> [layout]
Puck.Hosting!Puck.Hosting.HostMemory
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount
Puck.Hosting!Puck.Hosting.Jobs.MemoryPeakSplit
Puck.Hosting!Puck.Hosting.Jobs.MemorySegmentLimit
Puck.Hosting!Puck.Hosting.ProcFile
""";

    private const string EvaluationSets = """
Puck.Abstractions!Puck.Abstractions.FileLock [layout]
Puck.Abstractions!Puck.Abstractions.FileLock.IsContention`0(System.IO.IOException)Boolean
Puck.Abstractions!Puck.Abstractions.FileLock.Open`0(String,System.IO.FileAccess,System.IO.FileShare)System.IO.FileStream
Puck.Abstractions!Puck.Abstractions.FileLock.TryAcquireForDeletion`0(String)System.IO.FileStream
Puck.Abstractions!Puck.Abstractions.FileLock.TryAcquireShared`0(String)System.IO.FileStream
Puck.Abstractions!Puck.Abstractions.FileLock.TryAcquire`0(String)System.IO.FileStream
Puck.Confinement!Puck.Confinement.ConfinedDirectory.DeleteChild`0(String)Boolean instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.RemoveEntry`0(Microsoft.Win32.SafeHandles.SafeFileHandle,String)Boolean
""";
}
