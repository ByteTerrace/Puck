using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace EmitWxExecProbe;

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal unsafe struct PmxHeader
{
    public uint Magic;          // "PMX1" = 0x31584D50
    public ushort Version;      // 1
    public ushort Arch;         // 1 = x86_64
    public uint Flags;
    public uint SectionCount;   // 3
    public uint EntryRva;
    public uint TotalImageSize; // page-aligned total mapped size
    public fixed byte ModuleHash[32];
    public fixed byte Reserved[56];
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct PmxSectionHeader
{
    public uint Kind;           // 1=TEXT, 2=RODATA, 3=IMPORTS
    public uint Flags;          // 1=R, 2=W, 4=X
    public uint FileOffset;
    public uint FileSize;
    public uint VirtualRva;
    public uint VirtualSize;
    public ulong Reserved;
}

internal static unsafe class Win32
{
    public const uint MEM_COMMIT = 0x1000;
    public const uint MEM_RESERVE = 0x2000;
    public const uint MEM_RELEASE = 0x8000;
    public const uint PAGE_READONLY = 0x02;
    public const uint PAGE_READWRITE = 0x04;
    public const uint PAGE_EXECUTE_READ = 0x20;

    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern nint VirtualAlloc(nint lpAddress, nuint dwSize, uint flAllocationType, uint flProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool VirtualProtect(nint lpAddress, nuint dwSize, uint flNewProtect, out uint lpflOldProtect);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool VirtualFree(nint lpAddress, nuint dwSize, uint dwFreeType);

    [DllImport("kernel32.dll")]
    public static extern nint GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool FlushInstructionCache(nint hProcess, nint lpBaseAddress, nuint dwSize);
}

internal static unsafe class Program
{
    private const uint PageSize = 4096;
    private static long s_callbackCount;
    private static long s_lastCallbackPos;
    private static long s_lastCallbackTag;

    [UnmanagedCallersOnly]
    private static void OnTickNotify(long newPos, long tickTag)
    {
        s_callbackCount++;
        s_lastCallbackPos = newPos;
        s_lastCallbackTag = tickTag;
    }

    private static byte[] BuildPmxBlob(out int textSize, out int rodataSize)
    {
        const uint textRva = 0x0000;
        const uint rodataRva = 0x1000;
        const uint iatRva = 0x2000;

        // .text: PuckCall tick_step(i64 pos_q48 [rdi], i64 stick_q48 [rsi], i64 speed_q48 [rdx]) -> i64 [rax]
        var code = new List<byte>(64);
        void Emit(params byte[] bytes) => code.AddRange(bytes);
        void EmitDisp32(uint targetRva, int instrLen)
        {
            int nextRipRva = code.Count + 4; // disp32 is at end of instruction
            _ = instrLen;
            int disp = checked((int)targetRva - nextRipRva);
            Span<byte> buf = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(buf, disp);
            code.AddRange(buf.ToArray());
        }

        Emit(0x53);                                     // push rbx (aligns rsp%16 == 0)
        Emit(0x48, 0x89, 0xF0);                         // mov rax, rsi
        Emit(0x48, 0xF7, 0xEA);                         // imul rdx (rdx:rax = stick * speed)
        Emit(0x48, 0x05, 0x00, 0x80, 0x00, 0x00);       // add rax, 0x8000
        Emit(0x48, 0x83, 0xD2, 0x00);                   // adc rdx, 0
        Emit(0x48, 0x0F, 0xAC, 0xD0, 0x10);             // shrd rax, rdx, 16
        Emit(0x48, 0x01, 0xF8);                         // add rax, rdi (pos + delta)

        Emit(0x48, 0x8B, 0x0D);                         // mov rcx, [rip + disp32] (clamp_max)
        EmitDisp32(rodataRva + 0, 7);
        Emit(0x48, 0x39, 0xC8);                         // cmp rax, rcx
        Emit(0x48, 0x0F, 0x4F, 0xC1);                   // cmovg rax, rcx

        Emit(0x48, 0x8B, 0x0D);                         // mov rcx, [rip + disp32] (clamp_min)
        EmitDisp32(rodataRva + 8, 7);
        Emit(0x48, 0x39, 0xC8);                         // cmp rax, rcx
        Emit(0x48, 0x0F, 0x4C, 0xC1);                   // cmovl rax, rcx

        Emit(0x48, 0x89, 0xC3);                         // mov rbx, rax
        Emit(0x48, 0x89, 0xDF);                         // mov rdi, rbx
        Emit(0xBE, 0x2A, 0x00, 0x00, 0x00);             // mov esi, 42
        Emit(0xFF, 0x15);                               // call qword ptr [rip + disp32] (.iat[0])
        EmitDisp32(iatRva + 0, 6);

        Emit(0x48, 0x89, 0xD8);                         // mov rax, rbx
        Emit(0x5B);                                     // pop rbx
        Emit(0xC3);                                     // ret

        textSize = code.Count;

        // .rodata: [0] clamp_max = +10.0 Q48.16, [8] clamp_min = -10.0 Q48.16
        byte[] rodata = new byte[16];
        BinaryPrimitives.WriteInt64LittleEndian(rodata.AsSpan(0, 8), 10L << 16);
        BinaryPrimitives.WriteInt64LittleEndian(rodata.AsSpan(8, 8), -10L << 16);
        rodataSize = rodata.Length;

        int headerSize = sizeof(PmxHeader); // 112
        int secTableSize = 3 * sizeof(PmxSectionHeader); // 96
        uint textOff = (uint)(headerSize + secTableSize);
        uint rodataOff = textOff + (uint)textSize;

        byte[] blob = new byte[rodataOff + (uint)rodataSize];
        fixed (byte* pBlob = blob)
        {
            var hdr = (PmxHeader*)pBlob;
            hdr->Magic = 0x31584D50; // "PMX1"
            hdr->Version = 1;
            hdr->Arch = 1;
            hdr->Flags = 0;
            hdr->SectionCount = 3;
            hdr->EntryRva = textRva;
            hdr->TotalImageSize = 3 * PageSize;

            var secs = (PmxSectionHeader*)(pBlob + headerSize);
            secs[0] = new PmxSectionHeader { Kind = 1, Flags = 5, FileOffset = textOff, FileSize = (uint)textSize, VirtualRva = textRva, VirtualSize = (uint)textSize };
            secs[1] = new PmxSectionHeader { Kind = 2, Flags = 1, FileOffset = rodataOff, FileSize = (uint)rodataSize, VirtualRva = rodataRva, VirtualSize = (uint)rodataSize };
            secs[2] = new PmxSectionHeader { Kind = 3, Flags = 1, FileOffset = 0, FileSize = 0, VirtualRva = iatRva, VirtualSize = 8 };
        }

        code.CopyTo(blob, (int)textOff);
        rodata.CopyTo(blob, (int)rodataOff);

        // Compute content hash with ModuleHash field zeroed, then store in header.
        byte[] hash = SHA256.HashData(blob);
        fixed (byte* pBlob = blob)
        {
            var hdr = (PmxHeader*)pBlob;
            Marshal.Copy(hash, 0, (nint)hdr->ModuleHash, 32);
        }
        return blob;
    }

    private static nint AllocateBridgeThunks(nint hostCallbackPtr, out nint win64ToPuck, out nint puckToWin64)
    {
        nint page = Win32.VirtualAlloc(0, PageSize, Win32.MEM_RESERVE | Win32.MEM_COMMIT, Win32.PAGE_READWRITE);
        if (page == 0) throw new InvalidOperationException($"VirtualAlloc thunks failed: {Marshal.GetLastWin32Error()}");

        // Thunk 1 (offset 0): Win64(rcx=fn, rdx=a0, r8=a1, r9=a2) -> PuckCall(rdi=a0, rsi=a1, rdx=a2)
        byte[] t1 =
        [
            0x57,                   // push rdi
            0x56,                   // push rsi
            0x48, 0x83, 0xEC, 0x08, // sub rsp, 8
            0x48, 0x89, 0xC8,       // mov rax, rcx
            0x48, 0x89, 0xD7,       // mov rdi, rdx
            0x4C, 0x89, 0xC6,       // mov rsi, r8
            0x4C, 0x89, 0xCA,       // mov rdx, r9
            0xFF, 0xD0,             // call rax
            0x48, 0x83, 0xC4, 0x08, // add rsp, 8
            0x5E,                   // pop rsi
            0x5F,                   // pop rdi
            0xC3                    // ret
        ];

        // Thunk 2 (offset 64): PuckCall(rdi=a0, rsi=a1) -> Win64(rcx=a0, rdx=a1)
        var t2 = new List<byte>(32)
        {
            0x48, 0x83, 0xEC, 0x28, // sub rsp, 40
            0x48, 0x89, 0xF9,       // mov rcx, rdi
            0x48, 0x89, 0xF2,       // mov rdx, rsi
            0x48, 0xB8              // mov rax, imm64
        };
        Span<byte> ptrBytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(ptrBytes, hostCallbackPtr);
        t2.AddRange(ptrBytes.ToArray());
        t2.AddRange([0xFF, 0xD0, 0x48, 0x83, 0xC4, 0x28, 0xC3]); // call rax; add rsp, 40; ret

        Marshal.Copy(t1, 0, page, t1.Length);
        Marshal.Copy(t2.ToArray(), 0, page + 64, t2.Count);

        if (!Win32.VirtualProtect(page, PageSize, Win32.PAGE_EXECUTE_READ, out _))
            throw new InvalidOperationException($"VirtualProtect thunks RX failed: {Marshal.GetLastWin32Error()}");
        Win32.FlushInstructionCache(Win32.GetCurrentProcess(), page, PageSize);

        win64ToPuck = page;
        puckToWin64 = page + 64;
        return page;
    }

    private static bool VerifyPmxHash(ReadOnlySpan<byte> blob, out double shaUs)
    {
        long t0 = Stopwatch.GetTimestamp();
        Span<byte> copy = stackalloc byte[blob.Length];
        blob.CopyTo(copy);
        Span<byte> expected = stackalloc byte[32];
        copy.Slice(24, 32).CopyTo(expected);
        copy.Slice(24, 32).Clear();
        Span<byte> actual = stackalloc byte[32];
        SHA256.HashData(copy, actual);
        bool ok = actual.SequenceEqual(expected);
        shaUs = (Stopwatch.GetTimestamp() - t0) * 1_000_000.0 / Stopwatch.Frequency;
        return ok;
    }

    private static (nint baseAddr, nint entryAddr) MapPmxStrictWx(byte[] blob, nint puckToWin64HostCb)
    {
        fixed (byte* pBlob = blob)
        {
            var hdr = (PmxHeader*)pBlob;
            if (hdr->Magic != 0x31584D50 || hdr->Version != 1 || hdr->SectionCount != 3)
                throw new InvalidDataException("Invalid PMX header");

            var secs = (PmxSectionHeader*)(pBlob + sizeof(PmxHeader));
            nint imageBase = Win32.VirtualAlloc(0, hdr->TotalImageSize, Win32.MEM_RESERVE | Win32.MEM_COMMIT, Win32.PAGE_READWRITE);
            if (imageBase == 0)
                throw new InvalidOperationException($"VirtualAlloc module failed: {Marshal.GetLastWin32Error()}");

            // Copy TEXT and RODATA while RW
            Buffer.MemoryCopy(pBlob + secs[0].FileOffset, (void*)(imageBase + (nint)secs[0].VirtualRva), PageSize, secs[0].FileSize);
            Buffer.MemoryCopy(pBlob + secs[1].FileOffset, (void*)(imageBase + (nint)secs[1].VirtualRva), PageSize, secs[1].FileSize);

            // Populate IAT while RW
            *(nint*)(imageBase + (nint)secs[2].VirtualRva) = puckToWin64HostCb;

            // Transition W^X: TEXT -> RX, RODATA+IAT -> R
            if (!Win32.VirtualProtect(imageBase + (nint)secs[0].VirtualRva, PageSize, Win32.PAGE_EXECUTE_READ, out _))
                throw new InvalidOperationException($"VirtualProtect TEXT RX failed: {Marshal.GetLastWin32Error()}");
            if (!Win32.VirtualProtect(imageBase + (nint)secs[1].VirtualRva, 2 * PageSize, Win32.PAGE_READONLY, out _))
                throw new InvalidOperationException($"VirtualProtect RODATA/IAT RO failed: {Marshal.GetLastWin32Error()}");

            Win32.FlushInstructionCache(Win32.GetCurrentProcess(), imageBase + (nint)secs[0].VirtualRva, PageSize);
            return (imageBase, imageBase + (nint)hdr->EntryRva);
        }
    }

    private static double Percentile(double[] sorted, double p)
    {
        int idx = Math.Clamp((int)Math.Ceiling(p * sorted.Length) - 1, 0, sorted.Length - 1);
        return sorted[idx];
    }

    public static int Main()
    {
        byte[] pmx = BuildPmxBlob(out int textBytes, out int rodataBytes);
        delegate* unmanaged<long, long, void> cbPtr = &OnTickNotify;
        nint thunkPage = AllocateBridgeThunks((nint)cbPtr, out nint win64ToPuck, out nint puckToWin64);
        var invoker = (delegate* unmanaged[Stdcall]<nint, long, long, long, long>)win64ToPuck;

        try
        {
            if (!VerifyPmxHash(pmx, out double _))
                throw new InvalidDataException("PMX SHA-256 verification failed");

            // Functional verification
            var (baseAddr, entryAddr) = MapPmxStrictWx(pmx, puckToWin64);
            long pos = 1L << 16;          // 1.0
            long stick = 1L << 15;        // 0.5
            long speed = 4L << 16;        // 4.0 -> delta = 2.0 -> result = 3.0
            long res1 = invoker(entryAddr, pos, stick, speed);
            long expected1 = 3L << 16;
            if (res1 != expected1 || s_callbackCount != 1 || s_lastCallbackPos != expected1 || s_lastCallbackTag != 42)
                throw new Exception($"Functional check 1 failed: res={res1}, cb={s_callbackCount}, cbPos={s_lastCallbackPos}, tag={s_lastCallbackTag}");

            // Clamp verification (+10.0)
            long res2 = invoker(entryAddr, 9L << 16, 1L << 16, 5L << 16);
            if (res2 != (10L << 16))
                throw new Exception($"Clamp max check failed: {res2}");

            // Clamp verification (-10.0)
            long res3 = invoker(entryAddr, -9L << 16, -1L << 16, 5L << 16);
            if (res3 != (-10L << 16))
                throw new Exception($"Clamp min check failed: {res3}");

            // Warmup map/unmap & direct calls
            for (int i = 0; i < 20; i++)
            {
                _ = invoker(entryAddr, pos, stick, speed);
                var (b, e) = MapPmxStrictWx(pmx, puckToWin64);
                _ = invoker(e, pos, stick, speed);
                Win32.VirtualFree(b, 0, Win32.MEM_RELEASE);
            }

            // Benchmark 1: 500 full SHA-256 + VirtualAlloc + copy + VirtualProtect(RX/R) + call + VirtualFree cycles
            const int mapCycles = 500;
            double[] mapUs = new double[mapCycles];
            double[] shaUsArr = new double[mapCycles];
            for (int i = 0; i < mapCycles; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                if (!VerifyPmxHash(pmx, out double shaUs)) throw new Exception("hash");
                var (b, e) = MapPmxStrictWx(pmx, puckToWin64);
                long r = invoker(e, pos, stick, speed);
                Win32.VirtualFree(b, 0, Win32.MEM_RELEASE);
                long t1 = Stopwatch.GetTimestamp();
                if (r != expected1) throw new Exception("bad");
                shaUsArr[i] = shaUs;
                mapUs[i] = (t1 - t0) * 1_000_000.0 / Stopwatch.Frequency;
            }

            // Benchmark 2: 100,000 direct PuckCall invocations (with IAT callback)
            const int callIters = 100_000;
            long acc = 0;
            long c0 = Stopwatch.GetTimestamp();
            for (int i = 0; i < callIters; i++)
            {
                acc += invoker(entryAddr, pos, stick, speed);
            }
            long c1 = Stopwatch.GetTimestamp();
            double callNs = (c1 - c0) * 1_000_000_000.0 / (Stopwatch.Frequency * callIters);

            Win32.VirtualFree(baseAddr, 0, Win32.MEM_RELEASE);

            Array.Sort(mapUs);
            Array.Sort(shaUsArr);

            Console.WriteLine($"probe=emit-wx-exec status=PASS os={RuntimeInformation.OSDescription}");
            Console.WriteLine($"pmx_total_bytes={pmx.Length} text_bytes={textBytes} rodata_bytes={rodataBytes} header_plus_sec={sizeof(PmxHeader) + 3 * sizeof(PmxSectionHeader)} mapped_bytes={3 * PageSize}");
            Console.WriteLine($"functional_checks=PASS (pos=3.0->{res1}, clamp_max={res2}, clamp_min={res3}, callbacks={s_callbackCount}, acc={acc})");
            Console.WriteLine($"sha256_verify_us median={Percentile(shaUsArr, 0.5):F2} p95={Percentile(shaUsArr, 0.95):F2} max={shaUsArr[^1]:F2}");
            Console.WriteLine($"wx_map_call_unmap_us_500 median={Percentile(mapUs, 0.5):F2} p95={Percentile(mapUs, 0.95):F2} max={mapUs[^1]:F2}");
            Console.WriteLine($"direct_puckcall_with_iat_cb_ns_100k avg={callNs:F2}");
            return 0;
        }
        finally
        {
            Win32.VirtualFree(thunkPage, 0, Win32.MEM_RELEASE);
        }
    }
}
