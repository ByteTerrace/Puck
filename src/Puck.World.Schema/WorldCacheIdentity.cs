namespace Puck.World;

/// <summary>Reviewed hidden dependencies for world derivations that use the compile store and boot counters.</summary>
public static class WorldCacheIdentity {
    /// <summary>Gets dependencies that only maintain the composition or chunk cache and count boot work.</summary>
    public static IReadOnlyDictionary<string, string> Composition { get; } = Build(compiler: false);

    /// <summary>Gets the composition dependencies and the compiler's background writer cleanup.</summary>
    public static IReadOnlyDictionary<string, string> Compiler { get; } = Build(compiler: true);

    private static IReadOnlyDictionary<string, string> Build(bool compiler) {
        var members = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(Retention, "Cache retention inventories entries and evicts them. A miss derives the same bytes.");
        Add(Counters, "Boot counters record work and expose the counts to readers.");
        if (compiler) { Add(WriterCleanup, "The background writer returns spare allocator pages after draining its queue."); }
        return members;

        void Add(string names, string reason) {
            foreach (var name in names.Split('\n')) { members.Add(name, reason); }
        }
    }

    private const string Retention = """
Puck.Abstractions!Puck.Abstractions.CacheBound.get_LowWater`0()Puck.Abstractions.CacheBound instance
Puck.Abstractions!Puck.Abstractions.CacheBound.get_MaxBytes`0()Int64 instance
Puck.Abstractions!Puck.Abstractions.CacheBound.get_MinEntries`0()Int32 instance
Puck.Abstractions!Puck.Abstractions.CacheBound.set_MaxBytes`0(Int64)Void modreq(System.Runtime.CompilerServices.IsExternalInit) instance
Puck.Abstractions!Puck.Abstractions.CacheBound.set_MaxEntries`0(Int32)Void modreq(System.Runtime.CompilerServices.IsExternalInit) instance
Puck.Abstractions!Puck.Abstractions.CacheEntry [layout]
Puck.Abstractions!Puck.Abstractions.CacheEntry..ctor`0(String,System.DateTime,Int64)Void instance
Puck.Abstractions!Puck.Abstractions.CacheEntry.get_Bytes`0()Int64 instance
Puck.Abstractions!Puck.Abstractions.CacheEntry.get_LastUsedUtc`0()System.DateTime instance
Puck.Abstractions!Puck.Abstractions.CacheEntry.get_Path`0()String instance
Puck.Abstractions!Puck.Abstractions.CacheRetentionResult [layout]
Puck.Abstractions!Puck.Abstractions.CacheRetentionResult..ctor`0(Int32,Int64,Int32,Int64)Void instance
Puck.Abstractions!Puck.Abstractions.CacheRetentionResult.get_KeptBytes`0()Int64 instance
Puck.Abstractions!Puck.Abstractions.CacheRetentionResult.get_Kept`0()Int32 instance
Puck.Confinement!Puck.Confinement.AtomicFile.IsAbandoned`0(String)Boolean
Puck.Confinement!Puck.Confinement.AtomicFile/WriterClaim.IsRunning`0(Int32,Int64)Boolean
Puck.Confinement!Puck.Confinement.ConfinedDirectory.Child`0(String,Boolean)Puck.Confinement.ConfinedDirectory instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.DeleteFile`0(String)Boolean instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.Descend`0(String,Boolean)Puck.Confinement.ConfinedDirectory instance
Puck.Confinement!Puck.Confinement.ConfinedDirectory.OpenDirectory`0(Microsoft.Win32.SafeHandles.SafeFileHandle,String,Boolean)Microsoft.Win32.SafeHandles.SafeFileHandle
Puck.Confinement!Puck.Confinement.ConfinedDirectory.SplitRelative`0(String)String[]
Puck.Confinement!Puck.Confinement.ConfinedDirectory.Walk`0()System.Collections.Generic.IEnumerable`1<Puck.Confinement.ConfinedTreeEntry> instance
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
Puck.Confinement!Puck.Confinement.ConfinedEntry.get_Kind`0()Puck.Confinement.ConfinedEntryKind instance
Puck.Confinement!Puck.Confinement.ConfinedEntry.get_LastWriteTimeUtc`0()System.DateTime instance
Puck.Confinement!Puck.Confinement.ConfinedEntry.get_Length`0()Int64 instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry [layout]
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry..ctor`0(String,Puck.Confinement.ConfinedEntry,Puck.Confinement.ConfinedDirectory)Void instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry.get_Directory`0()Puck.Confinement.ConfinedDirectory instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry.get_Entry`0()Puck.Confinement.ConfinedEntry instance
Puck.Confinement!Puck.Confinement.ConfinedTreeEntry.get_Path`0()String instance
""";

    private const string Counters = """
Puck.Abstractions!Puck.Abstractions.Counting.IWorkCounterSource.get_WorkKinds`0()System.ReadOnlySpan`1<Puck.Abstractions.Counting.WorkKind> instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkKindRegistry [layout]
Puck.Abstractions!Puck.Abstractions.Counting.WorkKindRegistry..ctor`0()Void instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkKindRegistry.Add`0(Puck.Abstractions.Counting.WorkKind)Puck.Abstractions.Counting.WorkKind instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkKindRegistry.Declare`0(String,String,Puck.Abstractions.Counting.WorkClass)Puck.Abstractions.Counting.WorkKind instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkKindRegistry.get_Kinds`0()System.ReadOnlySpan`1<Puck.Abstractions.Counting.WorkKind> instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkLedger`1 [layout]
Puck.Abstractions!Puck.Abstractions.Counting.WorkLedger`1..ctor`0(!0)Void instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkLedger`1.ClearPeaks`0()Void instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkLedger`1.TryRead`0(Puck.Abstractions.Counting.WorkKind,Int64&)Boolean instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkLedger`1.get_Counters`0()!0 instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkLedger`1.get_Name`0()String instance
Puck.Abstractions!Puck.Abstractions.Counting.WorkLedger`1.get_WorkKinds`0()System.ReadOnlySpan`1<Puck.Abstractions.Counting.WorkKind> instance
""";

    private const string WriterCleanup = """
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemoryReading [layout]
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemoryReading..cctor`0()Void
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemoryReading..ctor`0(Puck.Abstractions.Gpu.GpuMemoryReadingState,UInt64,Boolean,Puck.Abstractions.Gpu.GpuMemorySegments,Puck.Abstractions.Gpu.GpuSegmentReading[])Void instance
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemoryReading.get_Absent`0()Puck.Abstractions.Gpu.GpuMemoryReading
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemorySegment [layout]
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemorySegment.Equals`0(Puck.Abstractions.Gpu.GpuMemorySegment)Boolean instance
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemorySegment.get_Pool`0()Puck.Abstractions.Memory.PhysicalMemory instance
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemorySegment.op_Equality`0(Puck.Abstractions.Gpu.GpuMemorySegment,Puck.Abstractions.Gpu.GpuMemorySegment)Boolean
Puck.Abstractions!Puck.Abstractions.Gpu.GpuMemorySegment.op_Inequality`0(Puck.Abstractions.Gpu.GpuMemorySegment,Puck.Abstractions.Gpu.GpuMemorySegment)Boolean
Puck.Abstractions!Puck.Abstractions.Gpu.GpuSegmentReading [layout]
Puck.Abstractions!Puck.Abstractions.Memory.IAllocatorStatistics [layout]
Puck.Abstractions!Puck.Abstractions.Memory.IAllocatorStatistics.ReturnThreadPages`0(Boolean)Void instance
Puck.Abstractions!Puck.Abstractions.Memory.PhysicalMemory [layout]
Puck.Hosting!<PrivateImplementationDetails> [layout]
Puck.Hosting!Puck.Hosting.HostMemory [layout]
Puck.Hosting!Puck.Hosting.HostMemory..cctor`0()Void
Puck.Hosting!Puck.Hosting.HostMemory.<CloseHandle>g____PInvoke|CloseHandle_0`0(IntPtr)Int32
Puck.Hosting!Puck.Hosting.HostMemory.<GetProcessMemoryInfo>g____PInvoke|GetProcessMemoryInfo_0`0(IntPtr,Puck.Hosting.HostMemory/ProcessMemoryCountersEx2*,UInt32)Int32
Puck.Hosting!Puck.Hosting.HostMemory.<GlobalMemoryStatusEx>g____PInvoke|GlobalMemoryStatusEx_0`0(Puck.Hosting.HostMemory/MemoryStatusEx*)Int32
Puck.Hosting!Puck.Hosting.HostMemory.<OpenProcess>g____PInvoke|OpenProcess_0`0(UInt32,Int32,UInt32)IntPtr
Puck.Hosting!Puck.Hosting.HostMemory.<QueryMemoryResourceNotification>g____PInvoke|QueryMemoryResourceNotification_0`0(IntPtr,Int32*)Int32
Puck.Hosting!Puck.Hosting.HostMemory.AdmissibleBytes`0()System.Nullable`1<Int64>
Puck.Hosting!Puck.Hosting.HostMemory.AvailablePhysicalBytes`0()System.Nullable`1<Int64>
Puck.Hosting!Puck.Hosting.HostMemory.CloseHandle`0(IntPtr)Boolean
Puck.Hosting!Puck.Hosting.HostMemory.CommitBytes`0()System.Nullable`1<System.ValueTuple`2<Int64,Int64>>
Puck.Hosting!Puck.Hosting.HostMemory.CreateMemoryResourceNotification`0(Int32)IntPtr
Puck.Hosting!Puck.Hosting.HostMemory.GetProcessMemoryInfo`0(IntPtr,Puck.Hosting.HostMemory/ProcessMemoryCountersEx2&,UInt32)Boolean
Puck.Hosting!Puck.Hosting.HostMemory.GlobalMemoryStatusEx`0(Puck.Hosting.HostMemory/MemoryStatusEx&)Boolean
Puck.Hosting!Puck.Hosting.HostMemory.InstalledPhysicalBytes`0()System.Nullable`1<Int64>
Puck.Hosting!Puck.Hosting.HostMemory.LowMemorySignaled`0()Boolean
Puck.Hosting!Puck.Hosting.HostMemory.MemInfoBytes`0(System.ReadOnlySpan`1<Byte>,String)System.Nullable`1<Int64>
Puck.Hosting!Puck.Hosting.HostMemory.OpenProcess`0(UInt32,Boolean,UInt32)IntPtr
Puck.Hosting!Puck.Hosting.HostMemory.PrivateResidentBytes`0(Int32)System.Nullable`1<Int64>
Puck.Hosting!Puck.Hosting.HostMemory.QueryMemoryResourceNotification`0(IntPtr,Boolean&)Boolean
Puck.Hosting!Puck.Hosting.HostMemory.Status`0()System.Nullable`1<Puck.Hosting.HostMemory/MemoryStatusEx>
Puck.Hosting!Puck.Hosting.HostMemory/<>c [layout]
Puck.Hosting!Puck.Hosting.HostMemory/<>c..cctor`0()Void
Puck.Hosting!Puck.Hosting.HostMemory/<>c..ctor`0()Void instance
Puck.Hosting!Puck.Hosting.HostMemory/<>c.<.cctor>b__.cctor_0`0()IntPtr instance
Puck.Hosting!Puck.Hosting.HostMemory/MemoryStatusEx [layout]
Puck.Hosting!Puck.Hosting.HostMemory/ProcessMemoryCountersEx2 [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount..cctor`0()Void
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount..ctor`0(System.Func`1<System.Nullable`1<Int64>>,System.Nullable`1<Int64>,System.Func`1<Int64>,System.Func`1<Boolean>,System.Action,System.Nullable`1<Int64>)Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.AuthoringMarginOf`0(Int64)Int64
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.AuthoringSum`0(Int64[])Int64
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.ByClass`0(Int32,Puck.Abstractions.Memory.MemoryClass)Int32
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.DefaultBudgetOf`0(Int64)Int64
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.ForcedPastRoom`0(Puck.Abstractions.Memory.PhysicalMemory)Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.HeadroomOf`0(Int64)Int64
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.HeldOf`0(Puck.Abstractions.Memory.PhysicalMemory)Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.LimitOf`0(Puck.Abstractions.Memory.PhysicalMemory)System.Nullable`1<Int64> instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.MachineLimit`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.MachineLimit`0(Int64)Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.MeasuredLimit`0(Int64)System.Nullable`1<Int64> instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.NotePressure`0(Puck.Abstractions.Memory.PhysicalMemory)Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.OwnerIndexOf`0(Puck.Hosting.Jobs.MemoryAllowance,Puck.Abstractions.Memory.MemoryClass)Int32
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.PlayHeldOf`0(Puck.Abstractions.Memory.PhysicalMemory)Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.PlayPromisedOf`0(Puck.Abstractions.Memory.PhysicalMemory)Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.Press`0(Int32)Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.PromisedOf`0(Puck.Abstractions.Memory.PhysicalMemory)Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.ReadBeyond`0()Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.RecordBeyond`0(Int64)Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.RefusedLimitOf`0(Puck.Hosting.Jobs.MemoryAccount/SegmentState)System.Nullable`1<Int64> instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.ReturnThreadMemory`0()Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.SpendLimitOf`0(Int64)Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_AuthoringHeld`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_AuthoringMargin`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_AuthoringPromised`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_BarHeld`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_DefaultBudget`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_Headroom`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_HostBudget`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_ReturningAllocator`0()Puck.Abstractions.Memory.IAllocatorStatistics
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_Shared`0()Puck.Hosting.Jobs.MemoryAccount
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount.get_ThreadReturnInterval`0()Int64
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/<>O [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/<>c [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/<>c..cctor`0()Void
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/<>c..ctor`0()Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/<>c.<.ctor>b__.ctor_0`0()Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/<>c.<.ctor>b__.ctor_1`0(Puck.Hosting.Jobs.MemoryAccount)Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/FamilyEntry [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/Owner [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/Owner.get_HeldLocked`0()Int64 instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/PoolState [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/PoolState..ctor`0()Void instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/SampledOwner [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/SegmentState [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/SegmentState.get_Owner`0()Puck.Hosting.Jobs.MemoryAccount/Owner instance
Puck.Hosting!Puck.Hosting.Jobs.MemoryAccount/SegmentState.get_Segment`0()Puck.Abstractions.Gpu.GpuMemorySegment instance
Puck.Hosting!Puck.Hosting.Jobs.MemorySegmentLimit [layout]
Puck.Hosting!Puck.Hosting.Jobs.MemorySegmentLimit.get_Segment`0()Puck.Abstractions.Gpu.GpuMemorySegment instance
Puck.Hosting!Puck.Hosting.Jobs.MemorySegmentLimit.get_SpendLimit`0()Int64 instance
""";
}
