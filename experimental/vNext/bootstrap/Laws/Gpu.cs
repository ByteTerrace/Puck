using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Laws;

// Chooses the first Vulkan 1.3+ device with a graphics+compute queue and requests dynamic rendering and
// synchronization2 (spec/frame.md §1). Resolves commands via `vkGetInstanceProcAddr` and
// `vkGetDeviceProcAddr`. Missing loader or candidate throws `"not run: ..."`; device creation errors fail the test.
public sealed unsafe class Gpu : IDisposable {
    readonly Mutex turn;
    readonly nint instance;
    readonly nint device;
    readonly delegate* unmanaged<nint, byte*, nint> gipa;
    readonly delegate* unmanaged<nint, byte*, nint> gdpa;
    readonly byte[] memoryProperties = new byte[1024];
    readonly List<nint> blocks = [];
    readonly List<Action> cleanup = [];

    public bool Int64Shaders { get; }
    public nint Physical { get; }
    public nint Queue { get; }
    public uint Family { get; }
    public string DeviceName { get; } = "";

    Gpu(nint lib, Mutex turn) {
        this.turn = turn;
        gipa = (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(lib, "vkGetInstanceProcAddr");
        var app = Alloc<AppInfo>();
        app->SType = 0;
        app->ApiVersion = (1u << 22) | (3u << 12);
        var ici = Alloc<InstanceInfo>();
        ici->SType = 1;
        ici->App = app;
        nint inst;
        Check(((delegate* unmanaged<InstanceInfo*, nint, nint*, int>)I(0, "vkCreateInstance"))(ici, 0, &inst), "vkCreateInstance");
        instance = inst;
        uint n = 0;
        var enumerate = (delegate* unmanaged<nint, uint*, nint*, int>)I(inst, "vkEnumeratePhysicalDevices");
        Check(enumerate(inst, &n, null), "vkEnumeratePhysicalDevices");
        var devices = new nint[n];
        fixed (nint* p = devices) {
            Check(enumerate(inst, &n, p), "vkEnumeratePhysicalDevices");
        }
        var props = (delegate* unmanaged<nint, byte*, void>)I(inst, "vkGetPhysicalDeviceProperties2");
        var queues = (delegate* unmanaged<nint, uint*, uint*, void>)I(inst, "vkGetPhysicalDeviceQueueFamilyProperties");
        foreach (var d in devices) {
            var p2 = (byte*)Alloc(1024 + 1024);
            var driver = p2 + 1024;
            *(uint*)p2 = 1000059001;                       // VkPhysicalDeviceProperties2
            *(nint*)(p2 + 8) = (nint)driver;
            *(uint*)driver = 1000196000;                   // VkPhysicalDeviceDriverProperties
            props(d, p2);
            var api = *(uint*)(p2 + 16);
            if (api < ((1u << 22) | (3u << 12))) continue;
            uint qn = 0;
            queues(d, &qn, null);
            var q = new uint[qn * 6];
            fixed (uint* pq = q) {
                queues(d, &qn, pq);
            }
            var family = Enumerable.Range(0, (int)qn).Cast<int?>().FirstOrDefault(i => (q[6 * i!.Value] & 3) == 3);
            if (family is null) continue;
            Physical = d;
            Family = (uint)family;
            DeviceName = Marshal.PtrToStringUTF8((nint)(p2 + 16 + 20))!;
            break;
        }
        if (Physical == 0) {
            DeviceName = "";
            Close();
            throw new LawFailure("not run: no Vulkan device (no Vulkan 1.3 device with a graphics and compute queue)");
        }
        fixed (byte* m = memoryProperties) {
            ((delegate* unmanaged<nint, byte*, void>)I(inst, "vkGetPhysicalDeviceMemoryProperties"))(Physical, m);
        }
        var prio = Alloc<float>();
        *prio = 1;
        var qci = Alloc<QueueInfo>();
        qci->SType = 2;
        qci->Family = Family;
        qci->Count = 1;
        qci->Priorities = prio;
        var v13 = Alloc<Vulkan13Features>();
        v13->SType = 53;
        v13->Synchronization2 = 1;
        v13->DynamicRendering = 1;
        var dci = Alloc<DeviceInfo>();
        dci->SType = 3;
        dci->Next = v13;
        dci->QueueInfoCount = 1;
        dci->QueueInfos = qci;
        // VkPhysicalDeviceFeatures has 55 VkBool32 members. shaderInt64 follows shaderFloat64.
        const int shaderInt64 = 40;
        var available = (uint*)Alloc(55 * sizeof(uint));
        ((delegate* unmanaged<nint, uint*, void>)I(inst, "vkGetPhysicalDeviceFeatures"))(Physical, available);
        var features = (uint*)Alloc(55 * sizeof(uint));
        features[shaderInt64] = available[shaderInt64];
        Int64Shaders = available[shaderInt64] != 0;
        dci->Features = features;
        nint dev;
        Check(((delegate* unmanaged<nint, DeviceInfo*, nint, nint*, int>)I(inst, "vkCreateDevice"))(Physical, dci, 0, &dev), "vkCreateDevice");
        device = dev;
        gdpa = (delegate* unmanaged<nint, byte*, nint>)I(inst, "vkGetDeviceProcAddr");
        nint queue;
        ((delegate* unmanaged<nint, uint, uint, nint*, void>)D("vkGetDeviceQueue"))(dev, Family, 0, &queue);
        Queue = queue;
    }

    public static Gpu Open() {
        if (!NativeLibrary.TryLoad(OperatingSystem.IsWindows() ? "vulkan-1.dll" : "libvulkan.so.1", out var lib)) {
            throw new LawFailure("not run: no Vulkan device (the Vulkan loader is not installed)");
        }
        var turn = new Mutex(false, "puck-vnext-laws-desktop");
        try {
            if (!turn.WaitOne(TimeSpan.FromSeconds(30))) {
                turn.Dispose();
                throw new LawFailure("not run: another law has the graphics card");
            }
        } catch (AbandonedMutexException) { }
        try {
            return new Gpu(lib, turn);
        } catch {
            turn.ReleaseMutex();
            turn.Dispose();
            throw;
        }
    }

    public T* Alloc<T>() where T : unmanaged => (T*)Alloc(sizeof(T));

    public void* Alloc(int bytes) {
        var p = NativeMemory.AllocZeroed((nuint)bytes);
        blocks.Add((nint)p);
        return p;
    }

    public byte* Utf8(string s) {
        var b = Encoding.UTF8.GetBytes(s + "\0");
        var p = (byte*)Alloc(b.Length);
        b.CopyTo(new Span<byte>(p, b.Length));
        return p;
    }

    nint Name(nint scope, string name, delegate* unmanaged<nint, byte*, nint> get) {
        var f = get(scope, Utf8(name));
        return f != 0 ? f : throw new LawFailure($"{name} is not exported by the loader or device");
    }

    public nint I(nint inst, string name) => Name(inst, name, gipa);
    public nint D(string name) => Name(device, name, gdpa);
    public nint Device => device;

    public static void Check(int result, string what) {
        if (result != 0) throw new LawFailure($"{what} returned VkResult {result}");
    }

    // Registers vkDestroy*(device, handle, null) or vkFreeMemory to run in reverse order before vkDestroyDevice.
    public void Destroy(string function, ulong handle) {
        var f = D(function);
        var d = device;
        cleanup.Add(() => ((delegate* unmanaged<nint, ulong, nint, void>)f)(d, handle, 0));
    }

    // Returns a memory type index satisfying all flags among the allowed bitmask.
    public uint MemoryType(uint allowed, uint flags) {
        var count = BitConverter.ToUInt32(memoryProperties, 0);
        for (var i = 0; i < count; i++) {
            var f = BitConverter.ToUInt32(memoryProperties, 4 + 8 * i);
            if ((allowed & (1u << i)) != 0 && (f & flags) == flags) return (uint)i;
        }
        throw new LawFailure($"no memory type with flags {flags:x} among {allowed:x}");
    }

    public ulong ShaderModule(byte[] spirv) {
        var info = Alloc<ShaderModuleInfo>();
        info->SType = 16;
        info->Size = (nuint)spirv.Length;
        var code = (uint*)Alloc(spirv.Length);
        Marshal.Copy(spirv, 0, (nint)code, spirv.Length);
        info->Code = code;
        ulong m;
        Check(((delegate* unmanaged<nint, ShaderModuleInfo*, nint, ulong*, int>)D("vkCreateShaderModule"))(device, info, 0, &m), "vkCreateShaderModule");
        Destroy("vkDestroyShaderModule", m);
        return m;
    }
    void Close() {
        if (device != 0) {
            ((delegate* unmanaged<nint, int>)D("vkDeviceWaitIdle"))(device);
            for (var i = cleanup.Count - 1; i >= 0; i--) cleanup[i]();
            ((delegate* unmanaged<nint, nint, void>)I(instance, "vkDestroyDevice"))(device, 0);
        }
        if (instance != 0) ((delegate* unmanaged<nint, nint, void>)I(instance, "vkDestroyInstance"))(instance, 0);
        foreach (var b in blocks) NativeMemory.Free((void*)b);
    }

    public void Dispose() {
        Close();
        turn.ReleaseMutex();
        turn.Dispose();
    }

    // Vulkan 1.3 C layouts. Keep unused fields for their offsets and leave them zero.
    [StructLayout(LayoutKind.Sequential)] public struct AppInfo { public int SType; public void* Next; public byte* Name; public uint Version; public byte* Engine; public uint EngineVersion; public uint ApiVersion; }
    [StructLayout(LayoutKind.Sequential)] public struct InstanceInfo { public int SType; public void* Next; public uint Flags; public AppInfo* App; public uint LayerCount; public byte** Layers; public uint ExtensionCount; public byte** Extensions; }
    [StructLayout(LayoutKind.Sequential)] public struct QueueInfo { public int SType; public void* Next; public uint Flags; public uint Family; public uint Count; public float* Priorities; }
    [StructLayout(LayoutKind.Sequential)] public struct DeviceInfo { public int SType; public void* Next; public uint Flags; public uint QueueInfoCount; public QueueInfo* QueueInfos; public uint LayerCount; public byte** Layers; public uint ExtensionCount; public byte** Extensions; public void* Features; }
    [StructLayout(LayoutKind.Sequential)] public struct Vulkan13Features { public int SType; public void* Next; public uint RobustImageAccess, InlineUniformBlock, InlineUpdateAfterBind, PipelineCreationCacheControl, PrivateData, DemoteToHelper, TerminateInvocation, SubgroupSizeControl, ComputeFullSubgroups, Synchronization2, AstcHdr, ZeroInitializeWorkgroupMemory, DynamicRendering, IntegerDotProduct, Maintenance4; }
    [StructLayout(LayoutKind.Sequential)] public struct ShaderModuleInfo { public int SType; public void* Next; public uint Flags; public nuint Size; public uint* Code; }
}
