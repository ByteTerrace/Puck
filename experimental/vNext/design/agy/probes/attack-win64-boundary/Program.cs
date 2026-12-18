// Attack probe for core.md section 8 (PuckCall <-> Win64 thunks), section 4 (q48 multiply semantics),
// section 2/11 (self-embedded artifact hash vs CAS name), M6 (bcrypt Ed25519), and 64 KiB granularity.
// Every emitted byte below is hand-encoded; comments give the instruction.
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;

namespace AttackWin64Boundary;

internal static unsafe class Native
{
    [DllImport("kernel32.dll", SetLastError = true)] public static extern nint VirtualAlloc(nint a, nuint s, uint t, uint p);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool VirtualProtect(nint a, nuint s, uint p, out uint o);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool VirtualFree(nint a, nuint s, uint t);
    [DllImport("kernel32.dll")] public static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll")] public static extern bool FlushInstructionCache(nint p, nint a, nuint s);
    [DllImport("kernel32.dll")] public static extern void GetSystemInfo(out SYSTEM_INFO si);
    [DllImport("kernel32.dll")] public static extern nuint VirtualQuery(nint a, out MEMORY_BASIC_INFORMATION mbi, nuint len);
    [DllImport("bcrypt.dll")] public static extern int BCryptEnumAlgorithms(uint ops, out uint count, out nint list, uint flags);
    [DllImport("bcrypt.dll")] public static extern void BCryptFreeBuffer(nint p);
    [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)] public static extern int BCryptOpenAlgorithmProvider(out nint h, string alg, string? impl, uint flags);
    [DllImport("bcrypt.dll")] public static extern int BCryptCloseAlgorithmProvider(nint h, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEM_INFO { public ushort Arch, Res; public uint PageSize; public nint MinApp, MaxApp, ActiveMask; public uint NumProc, ProcType, AllocGranularity; public ushort Level, Rev; }
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORY_BASIC_INFORMATION { public nint BaseAddress, AllocationBase; public uint AllocationProtect; public ushort PartitionId; public nuint RegionSize; public uint State, Protect, Type; }
}

internal static unsafe class Program
{
    const uint MEM_COMMIT = 0x1000, MEM_RESERVE = 0x2000, MEM_RELEASE = 0x8000, PAGE_RW = 0x04, PAGE_RX = 0x20, PAGE_R = 0x02;

    static readonly List<byte> Code = new();
    static int Here => Code.Count;
    static void E(params byte[] b) => Code.AddRange(b);
    static void Imm64(long v) { var t = new byte[8]; BinaryPrimitives.WriteInt64LittleEndian(t, v); E(t); }
    static void Align16() { while (Code.Count % 16 != 0) E(0xCC); }

    // movdqa [rsp+disp32], xmmN  /  movdqa xmmN, [rsp+disp32]
    static void SaveXmm(int n, int disp) { if (n >= 8) E(0x66, 0x44, 0x0F, 0x7F); else E(0x66, 0x0F, 0x7F); E((byte)(0x84 | ((n & 7) << 3)), 0x24); Disp32(disp); }
    static void LoadXmm(int n, int disp) { if (n >= 8) E(0x66, 0x44, 0x0F, 0x6F); else E(0x66, 0x0F, 0x6F); E((byte)(0x84 | ((n & 7) << 3)), 0x24); Disp32(disp); }
    static void Disp32(int d) { var t = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(t, d); E(t); }

    [UnmanagedCallersOnly]
    static long ManagedLeaf(long a, long b) => a + b;

    static long RefTiesEven(long a, long b, bool saturate)
    {
        Int128 p = (Int128)a * b;
        Int128 q = p >> 16;                       // floor
        long r = (long)(p & 0xFFFF);
        if (r > 0x8000 || (r == 0x8000 && (q & 1) != 0)) q += 1;
        if (!saturate) return (long)q;            // wrap: low 64 bits
        if (q > long.MaxValue) return long.MaxValue;
        if (q < long.MinValue + 1) return long.MinValue + 1;
        return (long)q;
    }

    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "noop") return 0;
        Console.WriteLine($"probe=attack-win64-boundary os={RuntimeInformation.OSDescription} cpu={Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER")}");

        // ---------- Emit one code page ----------
        // [A] The design's Win64->PuckCall thunk, byte for byte from probes/emit-wx-exec/Program.cs:175-189.
        int designThunk = Here;
        E(0x57, 0x56, 0x48, 0x83, 0xEC, 0x08, 0x48, 0x89, 0xC8, 0x48, 0x89, 0xD7, 0x4C, 0x89, 0xC6, 0x4C, 0x89, 0xCA, 0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x08, 0x5E, 0x5F, 0xC3);
        int designThunkLen = Here - designThunk;
        Align16();

        // [B] Fixed Win64->PuckCall thunk: also preserves xmm6..xmm15 (Win64 nonvolatile, SysV volatile).
        int fixedThunk = Here;
        E(0x57, 0x56);                                  // push rdi; push rsi
        E(0x48, 0x81, 0xEC); Disp32(0xA8);              // sub rsp, 168 (160 xmm + 8 align)
        for (int n = 6; n <= 15; n++) SaveXmm(n, (n - 6) * 16);
        E(0x48, 0x89, 0xC8, 0x48, 0x89, 0xD7, 0x4C, 0x89, 0xC6, 0x4C, 0x89, 0xCA); // rax=rcx rdi=rdx rsi=r8 rdx=r9
        E(0xFF, 0xD0);                                  // call rax
        for (int n = 6; n <= 15; n++) LoadXmm(n, (n - 6) * 16);
        E(0x48, 0x81, 0xC4); Disp32(0xA8);              // add rsp, 168
        E(0x5E, 0x5F, 0xC3);                            // pop rsi; pop rdi; ret
        int fixedThunkLen = Here - fixedThunk;
        Align16();

        // [C] Win64 harness: long harness(thunk rcx, callee rdx): puts a pattern in xmm6, calls thunk(callee,0,0,0), returns xmm6.
        int harness = Here;
        E(0x48, 0x83, 0xEC, 0x38);                      // sub rsp, 0x38
        E(0xF3, 0x0F, 0x7F, 0x74, 0x24, 0x20);          // movdqu [rsp+0x20], xmm6 (preserve for our own caller)
        E(0x48, 0xB8); Imm64(0x1122334455667788);       // mov rax, pattern
        E(0x66, 0x48, 0x0F, 0x6E, 0xF0);                // movq xmm6, rax
        E(0x48, 0x89, 0xC8, 0x48, 0x89, 0xD1);          // mov rax, rcx; mov rcx, rdx
        E(0x31, 0xD2, 0x45, 0x31, 0xC0, 0x45, 0x31, 0xC9); // xor edx,edx; xor r8d,r8d; xor r9d,r9d
        E(0xFF, 0xD0);                                  // call rax
        E(0x66, 0x48, 0x0F, 0x7E, 0xF0);                // movq rax, xmm6
        E(0xF3, 0x0F, 0x6F, 0x74, 0x24, 0x20);          // movdqu xmm6, [rsp+0x20]
        E(0x48, 0x83, 0xC4, 0x38, 0xC3);                // add rsp, 0x38; ret
        Align16();

        // [D] SysV callee that uses xmm6 as scratch, which SysV AMD64 permits (all xmm are caller-saved).
        int clobberXmm6 = Here;
        E(0x0F, 0x57, 0xF6, 0x31, 0xC0, 0xC3);          // xorps xmm6,xmm6; xor eax,eax; ret
        Align16();

        // [E] q48 multiply exactly as the design's probe emits it (emit-wx-exec/Program.cs:98-102), SysV mul(a rdi, b rsi).
        int mulQ48 = Here;
        E(0x48, 0x89, 0xF8);                            // mov rax, rdi
        E(0x48, 0xF7, 0xEE);                            // imul rsi -> rdx:rax
        E(0x48, 0x05, 0x00, 0x80, 0x00, 0x00);          // add rax, 0x8000
        E(0x48, 0x83, 0xD2, 0x00);                      // adc rdx, 0
        E(0x48, 0x0F, 0xAC, 0xD0, 0x10);                // shrd rax, rdx, 16
        E(0xC3);
        Align16();

        // [F] Win64 native leaf: long leaf(a rcx, b rdx) = a + b
        int nativeLeaf = Here;
        E(0x48, 0x8D, 0x04, 0x11, 0xC3);                // lea rax,[rcx+rdx]; ret
        Align16();

        // [G] PuckCall->Win64 thunk (design shape, emit-wx-exec/Program.cs:192-202) with two target slots patched later.
        int designOut = Here;
        E(0x48, 0x83, 0xEC, 0x28, 0x48, 0x89, 0xF9, 0x48, 0x89, 0xF2, 0x48, 0xB8);
        int designOutImm = Here; Imm64(0);
        E(0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x28, 0xC3);
        int designOutLen = Here - designOut;
        Align16();
        int designOutManaged = Here;
        E(0x48, 0x83, 0xEC, 0x28, 0x48, 0x89, 0xF9, 0x48, 0x89, 0xF2, 0x48, 0xB8);
        int designOutManagedImm = Here; Imm64(0);
        E(0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x28, 0xC3);
        Align16();

        // [H] SysV "module" function: push rbx; call [rip+slot]; pop rbx; ret. Two copies: slot0 -> native, slot1 -> managed.
        const int dataRva = 0x1000;
        int modNative = Here;
        E(0x53, 0xFF, 0x15); Disp32(dataRva + 0 - (Here + 4)); E(0x5B, 0xC3);
        Align16();
        int modManaged = Here;
        E(0x53, 0xFF, 0x15); Disp32(dataRva + 8 - (Here + 4)); E(0x5B, 0xC3);
        Align16();

        nint img = Native.VirtualAlloc(0, 0x2000, MEM_RESERVE | MEM_COMMIT, PAGE_RW);
        byte[] code = Code.ToArray();
        Marshal.Copy(code, 0, img, code.Length);
        *(long*)(img + designOutImm) = img + nativeLeaf;
        delegate* unmanaged<long, long, long> mleaf = &ManagedLeaf;
        *(long*)(img + designOutManagedImm) = (long)(nint)mleaf;
        *(nint*)(img + dataRva + 0) = img + designOut;
        *(nint*)(img + dataRva + 8) = img + designOutManaged;
        Native.VirtualProtect(img, 0x1000, PAGE_RX, out _);
        Native.VirtualProtect(img + dataRva, 0x1000, PAGE_R, out _);
        Native.FlushInstructionCache(Native.GetCurrentProcess(), img, 0x1000);

        // ---------- T1: xmm6 preservation across the Win64->PuckCall boundary ----------
        var h = (delegate* unmanaged<nint, nint, long>)(img + harness);
        long viaDesign = h(img + designThunk, img + clobberXmm6);
        long viaFixed = h(img + fixedThunk, img + clobberXmm6);
        Console.WriteLine($"T1 xmm6_after_design_thunk=0x{viaDesign:X16} expected=0x1122334455667788 {(viaDesign == 0x1122334455667788 ? "PRESERVED" : "CLOBBERED (Win64 ABI violated)")}");
        Console.WriteLine($"T1 xmm6_after_fixed_thunk=0x{viaFixed:X16} {(viaFixed == 0x1122334455667788 ? "PRESERVED" : "CLOBBERED")}");
        Console.WriteLine($"T1 thunk_bytes design_in={designThunkLen} fixed_in={fixedThunkLen} design_out={designOutLen} (out thunk handles <=4 int args, no stack args, no float args)");

        // ---------- T2: what the design's 112 ns measures ----------
        var callDesign = (delegate* unmanaged[SuppressGCTransition]<nint, long, long, long, long>)(img + designThunk);
        var callFixed = (delegate* unmanaged[SuppressGCTransition]<nint, long, long, long, long>)(img + fixedThunk);
        var callManagedPath = (delegate* unmanaged<nint, long, long, long, long>)(img + designThunk);
        if (callDesign(img + modNative, 2, 3, 0) != 5 || callFixed(img + modNative, 2, 3, 0) != 5 || callManagedPath(img + modManaged, 2, 3, 0) != 5)
            throw new Exception("T2 functional check failed");
        for (int rep = 0; rep < 3; rep++)
        {
            nint mn = img + modNative, mm = img + modManaged;
            long acc = 0; const int N = 5_000_000, NM = 1_000_000;
            long t0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < N; i++) acc += callDesign(mn, 2, 3, 0);
            long t1 = Stopwatch.GetTimestamp();
            for (int i = 0; i < N; i++) acc += callFixed(mn, 2, 3, 0);
            long t2 = Stopwatch.GetTimestamp();
            for (int i = 0; i < NM; i++) acc += callManagedPath(mm, 2, 3, 0);
            long t3 = Stopwatch.GetTimestamp();
            double f = 1e9 / Stopwatch.Frequency;
            Console.WriteLine($"T2 rep={rep} ns_per_call native_chain_design_thunk={(t1 - t0) * f / N:F2} native_chain_fixed_thunk={(t2 - t1) * f / N:F2} chain_ending_in_managed_UnmanagedCallersOnly={(t3 - t2) * f / NM:F2} acc={acc}");
        }

        // ---------- T3: q48 multiply: emitted bytes vs the design's stated rule vs old Puck's rule ----------
        var mul = (delegate* unmanaged[SuppressGCTransition]<nint, long, long, long, long>)(img + fixedThunk);
        nint mulFn = img + mulQ48;
        (long a, long b, string what)[] edges =
        [
            (1, 0x8000, "0.5ulp tie, even below"), (3, 0x8000, "1.5ulp tie"), (-1, 0x8000, "-0.5ulp tie"), (-3, 0x8000, "-1.5ulp tie"),
            (1L << 40, 1L << 40, "2^24 * 2^24 overflow"), (long.MaxValue, 1L << 17, "MAX * 2.0"), (long.MinValue, 1L << 16, "MIN * 1.0"),
        ];
        foreach (var (a, b, what) in edges)
            Console.WriteLine($"T3 {what}: emitted={mul(mulFn, a, b, 0)} design_rule(ties-even,saturate)={RefTiesEven(a, b, true)} old_puck(ties-even,wrap)={RefTiesEven(a, b, false)}");
        var rng = new Random(20261218);
        int n3 = 1_000_000, misSpec = 0, misOld = 0, misSpecInRange = 0;
        for (int i = 0; i < n3; i++)
        {
            int sa = rng.Next(1, 48), sb = rng.Next(1, 48);
            long a = rng.NextInt64(-(1L << sa), 1L << sa), b = rng.NextInt64(-(1L << sb), 1L << sb);
            long e = mul(mulFn, a, b, 0), s = RefTiesEven(a, b, true), o = RefTiesEven(a, b, false);
            if (e != s) { misSpec++; if (s == o) misSpecInRange++; }
            if (e != o) misOld++;
        }
        Console.WriteLine($"T3 random_pairs={n3} emitted!=design_rule={misSpec} (of which in-range rounding-only={misSpecInRange}) emitted!=old_puck={misOld}");

        // ---------- T4: a format that embeds its own hash cannot be named by the hash of its bytes ----------
        byte[] blob = new byte[299];
        new Random(7).NextBytes(blob);
        blob.AsSpan(24, 32).Clear();
        byte[] artifactHash = SHA256.HashData(blob);         // core.md section 2: sha256(pmx_bytes_with_hash_zeroed)
        artifactHash.CopyTo(blob, 24);
        byte[] bytesHash = SHA256.HashData(blob);            // what "verify SHA-256 while streaming to CAS" computes
        Console.WriteLine($"T4 artifact_hash={Convert.ToHexString(artifactHash)[..16]} sha256(file_bytes)={Convert.ToHexString(bytesHash)[..16]} equal={artifactHash.AsSpan().SequenceEqual(bytesHash)}");

        // ---------- T5: does bcrypt.dll (listed in M6) provide Ed25519? ----------
        if (Native.BCryptEnumAlgorithms(0x10 /*BCRYPT_SIGNATURE_OPERATION*/, out uint cnt, out nint list, 0) == 0)
        {
            var names = new List<string>();
            for (int i = 0; i < cnt; i++) names.Add(Marshal.PtrToStringUni(*(nint*)(list + i * 16)) ?? "?");
            Native.BCryptFreeBuffer(list);
            Console.WriteLine($"T5 bcrypt_signature_algorithms={string.Join(",", names)}");
        }
        foreach (var name in new[] { "ED25519", "EDDSA", "Ed25519" })
        {
            int st = Native.BCryptOpenAlgorithmProvider(out nint ha, name, null, 0);
            Console.WriteLine($"T5 BCryptOpenAlgorithmProvider(\"{name}\") status=0x{st:X8}");
            if (st == 0) Native.BCryptCloseAlgorithmProvider(ha, 0);
        }

        // ---------- T6: page size and allocation granularity ----------
        Native.GetSystemInfo(out var si);
        nint r1 = Native.VirtualAlloc(0, 0x3000, MEM_RESERVE | MEM_COMMIT, PAGE_RW);
        nint tail = Native.VirtualAlloc(r1 + 0x3000, 0x1000, MEM_RESERVE | MEM_COMMIT, PAGE_RW);
        int tailErr = Marshal.GetLastWin32Error();
        Native.VirtualQuery(r1 + 0x3000, out var mbi, (nuint)sizeof(Native.MEMORY_BASIC_INFORMATION));
        Console.WriteLine($"T6 page={si.PageSize} granularity={si.AllocGranularity} image12k_base_mod64k={(long)r1 % 65536} alloc_in_tail_of_its_64k={(tail == 0 ? $"FAILED err={tailErr}" : "ok")} tail_state=0x{mbi.State:X} tail_region_bytes={mbi.RegionSize}");
        Native.VirtualFree(r1, 0, MEM_RELEASE);

        // ---------- T7: CPU features a single cross-machine .text must assume or dispatch ----------
        var l7 = X86Base.CpuId(7, 0);
        Console.WriteLine($"T7 sha_ni={(l7.Ebx >> 29) & 1} avx2={Avx2.IsSupported} bmi2={Bmi2.IsSupported} avx512f={Avx512F.IsSupported}");

        // ---------- T8: .NET process start, the floor under a per-edit compiler process ----------
        string self = Environment.ProcessPath!;
        var ms = new double[10];
        for (int i = 0; i < ms.Length; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            using var p = Process.Start(new ProcessStartInfo(self, "noop") { UseShellExecute = false, CreateNoWindow = true })!;
            p.WaitForExit();
            ms[i] = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        }
        double first = ms[0]; Array.Sort(ms);
        Console.WriteLine($"T8 dotnet_apphost_noop_start_ms first={first:F1} median={ms[5]:F1} min={ms[0]:F1} max={ms[^1]:F1}");

        Native.VirtualFree(img, 0, MEM_RELEASE);
        return 0;
    }
}
