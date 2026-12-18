// Probe: what does it cost to map emitted code (allocate RW, copy, flip to RX, flush, first call, free), and what does a
// call between modules cost, indirect through a patched import slot against a direct rel32 call?
// Usage: dotnet run mapcall.cs   (Windows: VirtualAlloc/VirtualProtect; Linux: mmap/mprotect, run under WSL or Linux)
using System.Diagnostics;
using System.Runtime.InteropServices;

unsafe {
    var win = OperatingSystem.IsWindows();
    Console.WriteLine($"{RuntimeInformation.OSDescription}; {RuntimeInformation.ProcessArchitecture}; {Environment.ProcessorCount} cpus");
    foreach (var size in new[] { 4096, 65536, 1 << 20 }) {
        var code = new byte[size];
        Array.Fill(code, (byte)0xCC);                       // int3 padding
        code[0] = 0xB8; code[1] = 42; code[5] = 0xC3;        // mov eax, 42; ret
        code[2] = code[3] = code[4] = 0;
        var alloc = new List<double>(); var protect = new List<double>(); var first = new List<double>(); var free = new List<double>();
        for (var i = 0; i < 300; i++) {
            var t0 = Stopwatch.GetTimestamp();
            var p = Os.MapRw(win, (nuint)size);
            code.AsSpan().CopyTo(new Span<byte>(p, size));
            var t1 = Stopwatch.GetTimestamp();
            Os.ProtectRx(win, p, (nuint)size);
            var t2 = Stopwatch.GetTimestamp();
            var r = ((delegate* unmanaged<int>)p)();
            var t3 = Stopwatch.GetTimestamp();
            if (r != 42) throw new Exception("bad call");
            Os.Unmap(win, p, (nuint)size);
            var t4 = Stopwatch.GetTimestamp();
            if (i < 20) continue;                           // warm-up
            alloc.Add(Us(t0, t1)); protect.Add(Us(t1, t2)); first.Add(Us(t2, t3)); free.Add(Us(t3, t4));
        }
        Console.WriteLine($"{size / 1024,5} KiB  map+copy {S(alloc)}  protect+flush {S(protect)}  first call {S(first)}  unmap {S(free)}  (us: median p90 max over 280)");
    }
    // Calls between modules: an emitted caller loops N times calling an emitted callee (x + 1) indirectly through a slot
    // the loader patched, or directly with rel32.
    const long N = 200_000_000;
    foreach (var indirect in new[] { true, false }) {
        var b = new List<byte>();
        if (win) {
            b.AddRange([0x53, 0x56, 0x48, 0x83, 0xEC, 0x28, 0x48, 0x89, 0xCE, 0x31, 0xDB]);   // push rbx; push rsi; sub rsp,28h; mov rsi,rcx; xor ebx,ebx
        } else {
            b.AddRange([0x53, 0x41, 0x54, 0x48, 0x83, 0xEC, 0x08, 0x49, 0x89, 0xFC, 0x31, 0xDB]); // push rbx; push r12; sub rsp,8; mov r12,rdi; xor ebx,ebx
        }
        var loop = b.Count;
        b.AddRange(win ? [0x89, 0xD9] : [0x89, 0xDF]);       // mov ecx|edi, ebx
        var callAt = b.Count;
        if (indirect) b.AddRange([0xFF, 0x15, 0, 0, 0, 0]); else b.AddRange([0xE8, 0, 0, 0, 0]);
        b.AddRange([0x89, 0xC3]);                            // mov ebx, eax
        b.AddRange(win ? [0x48, 0xFF, 0xCE] : [0x49, 0xFF, 0xCC]); // dec rsi | dec r12
        var jnzAt = b.Count;
        b.AddRange([0x75, 0]);                               // jnz loop
        b[jnzAt + 1] = (byte)(sbyte)(loop - (jnzAt + 2));
        b.AddRange(win ? [0x89, 0xD8, 0x48, 0x83, 0xC4, 0x28, 0x5E, 0x5B, 0xC3] : [0x89, 0xD8, 0x48, 0x83, 0xC4, 0x08, 0x41, 0x5C, 0x5B, 0xC3]);
        var calleeAt = 0x100; var slotAt = 0x200;
        while (b.Count < calleeAt) b.Add(0xCC);
        b.AddRange(win ? [0x8D, 0x41, 0x01, 0xC3] : [0x8D, 0x47, 0x01, 0xC3]); // lea eax,[rcx|rdi+1]; ret
        while (b.Count < slotAt + 8) b.Add(0);
        var img = b.ToArray();
        var rel = (indirect ? slotAt : calleeAt) - (callAt + (indirect ? 6 : 5));
        BitConverter.GetBytes(rel).CopyTo(img, callAt + (indirect ? 2 : 1));
        var p = Os.MapRw(win, 4096);
        img.CopyTo(new Span<byte>(p, img.Length));
        *(ulong*)(p + slotAt) = (ulong)(p + calleeAt);       // the loader's patch of the import slot
        Os.ProtectRx(win, p, 4096);
        var f = (delegate* unmanaged<long, int>)p;
        f(1000);
        var runs = new List<double>();
        for (var k = 0; k < 5; k++) {
            var t0 = Stopwatch.GetTimestamp();
            var r = f(N);
            var t1 = Stopwatch.GetTimestamp();
            if (r != (int)N) throw new Exception($"bad result {r}");
            runs.Add(Us(t0, t1) * 1000.0 / N);
        }
        runs.Sort();
        Console.WriteLine($"{(indirect ? "indirect call through slot" : "direct rel32 call        ")}: {runs[2]:F3} ns/call median of 5 (min {runs[0]:F3}, max {runs[4]:F3})");
        Os.Unmap(win, p, 4096);
    }
}

static double Us(long a, long b) => (b - a) * 1e6 / Stopwatch.Frequency;
static string S(List<double> v) { v.Sort(); return $"{v[v.Count / 2],7:F1} {v[v.Count * 9 / 10],7:F1} {v[^1],8:F1}"; }

static unsafe class Os {
    [DllImport("kernel32")] static extern byte* VirtualAlloc(byte* a, nuint size, uint type, uint protect);
    [DllImport("kernel32")] static extern int VirtualProtect(byte* a, nuint size, uint protect, uint* old);
    [DllImport("kernel32")] static extern int VirtualFree(byte* a, nuint size, uint type);
    [DllImport("kernel32")] static extern int FlushInstructionCache(nint process, byte* a, nuint size);
    [DllImport("kernel32")] static extern nint GetCurrentProcess();
    [DllImport("libc", EntryPoint = "mmap")] static extern byte* mmap(byte* a, nuint len, int prot, int flags, int fd, nint off);
    [DllImport("libc", EntryPoint = "mprotect")] static extern int mprotect(byte* a, nuint len, int prot);
    [DllImport("libc", EntryPoint = "munmap")] static extern int munmap(byte* a, nuint len);
    public static byte* MapRw(bool win, nuint size) {
        var p = win ? VirtualAlloc(null, size, 0x3000, 0x04) : mmap(null, size, 3, 0x22, -1, 0); // RW
        if (p == null || p == (byte*)-1) throw new Exception("map failed");
        return p;
    }
    public static void ProtectRx(bool win, byte* p, nuint size) {
        if (win) {
            uint old;
            if (VirtualProtect(p, size, 0x20, &old) == 0) throw new Exception("protect failed"); // PAGE_EXECUTE_READ
            FlushInstructionCache(GetCurrentProcess(), p, size);
        } else if (mprotect(p, size, 5) != 0) throw new Exception("mprotect failed");          // PROT_READ|PROT_EXEC
    }
    public static void Unmap(bool win, byte* p, nuint size) {
        if (win) VirtualFree(p, 0, 0x8000); else munmap(p, size);
    }
}
