using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;

unsafe class Program
{
    static int Main(string[] args)
    {
        if (args is ["--child-unprobed"])
            return RunStackTest(probed: false);
        if (args is ["--child-probed"])
            return RunStackTest(probed: true);
        if (args is ["--child-idiv-overflow"])
            return RunIdivOverflow();

        if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            throw new PlatformNotSupportedException();

        Console.WriteLine($"OS: {RuntimeInformation.OSDescription} X64 .NET {Environment.Version}");
        Console.WriteLine();

        // 1. Unprobed vs probed stack allocation in fresh child processes
        int unprobedExit = RunChild("--child-unprobed", out string unprobedOut);
        Console.WriteLine($"[Stack Unprobed 128 KiB] child exit=0x{unchecked((uint)unprobedExit):X8} ({unprobedExit})");
        if (!string.IsNullOrWhiteSpace(unprobedOut)) Console.WriteLine(unprobedOut.TrimEnd());

        int probedExit = RunChild("--child-probed", out string probedOut);
        Console.WriteLine($"[Stack Probed 128 KiB]   child exit={probedExit}");
        if (!string.IsNullOrWhiteSpace(probedOut)) Console.WriteLine(probedOut.TrimEnd());
        Console.WriteLine();

        // 2. Non-leaf PIC1 + RtlAddFunctionTable / RtlDeleteFunctionTable timing
        MeasureNonLeafWithUnwind();
        Console.WriteLine();

        // 3. IDIV hardware trap + negative fx tie-breaking differential
        int idivExit = RunChild("--child-idiv-overflow", out string idivOut);
        Console.WriteLine($"[IDIV Q48.16 Max/0.5] child exit=0x{unchecked((uint)idivExit):X8} ({idivExit})");
        if (!string.IsNullOrWhiteSpace(idivOut)) Console.WriteLine(idivOut.TrimEnd());

        CheckNegativeTies();
        return 0;
    }

    static int RunChild(string flag, out string stdout)
    {
        string dll = typeof(Program).Assembly.Location;
        var psi = new ProcessStartInfo("dotnet", $"\"{dll}\" {flag}")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var proc = Process.Start(psi)!;
        stdout = proc.StandardOutput.ReadToEnd();
        proc.WaitForExit();
        return proc.ExitCode;
    }

    static int RunStackTest(bool probed)
    {
        SetErrorMode(0x0003); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX
        byte[] code = probed
            ? [
                0xF3, 0x0F, 0x1E, 0xFA,             // endbr64
                0xB9, 0x20, 0x00, 0x00, 0x00,       // mov ecx, 32 (32 * 4096 = 0x20000)
                // loop:
                0x48, 0x81, 0xEC, 0x00, 0x10, 0x00, 0x00, // sub rsp, 0x1000
                0x85, 0x04, 0x24,                   // test [rsp], eax
                0xFF, 0xC9,                         // dec ecx
                0x75, 0xF2,                         // jnz loop (-14)
                0xC7, 0x04, 0x24, 0x2A, 0x00, 0x00, 0x00, // mov dword ptr [rsp], 42
                0x8B, 0x04, 0x24,                   // mov eax, [rsp]
                0x48, 0x81, 0xC4, 0x00, 0x00, 0x02, 0x00, // add rsp, 0x20000
                0xC3                                // ret
              ]
            : [
                0xF3, 0x0F, 0x1E, 0xFA,             // endbr64
                0x48, 0x81, 0xEC, 0x00, 0x00, 0x02, 0x00, // sub rsp, 0x20000
                0xC7, 0x04, 0x24, 0x2A, 0x00, 0x00, 0x00, // mov dword ptr [rsp], 42
                0x8B, 0x04, 0x24,                   // mov eax, [rsp]
                0x48, 0x81, 0xC4, 0x00, 0x00, 0x02, 0x00, // add rsp, 0x20000
                0xC3                                // ret
              ];

        nint p = VirtualAlloc(0, 4096, 0x3000, 4);
        if (p == 0) return 99;
        new Span<byte>((void*)p, code.Length).Clear();
        code.CopyTo(new Span<byte>((void*)p, code.Length));
        if (!VirtualProtect(p, 4096, 0x20, out _) || !FlushInstructionCache(-1, p, 4096)) return 98;

        int result = -1;
        var thread = new Thread(() =>
        {
            int dummy = 0;
            nuint stackProbe = (nuint)(&dummy);
            if (VirtualQuery((nint)stackProbe, out MEMORY_BASIC_INFORMATION mbi, (nuint)sizeof(MEMORY_BASIC_INFORMATION)) != 0)
            {
                nint guardCheck = (nint)mbi.BaseAddress - 4096;
                if (VirtualQuery(guardCheck, out MEMORY_BASIC_INFORMATION guardMbi, (nuint)sizeof(MEMORY_BASIC_INFORMATION)) != 0)
                {
                    Console.WriteLine($"  Thread stack current base=0x{(ulong)mbi.BaseAddress:X} next-lower Protect=0x{guardMbi.Protect:X} (PAGE_GUARD=0x100) gapFromRsp={(long)(stackProbe - (nuint)mbi.BaseAddress)} B");
                    Console.Out.Flush();
                }
            }
            result = ((delegate* unmanaged<int>)p)();
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        VirtualFree(p, 0, 0x8000);
        return result;
    }

    static void MeasureNonLeafWithUnwind()
    {
        // 2 pages: page 0 = text (RX), page 1 = ro (R) containing RUNTIME_FUNCTION + UNWIND_INFO
        byte[] image = new byte[8192];
        // Non-leaf at RVA 0x0000: endbr64; sub rsp, 0x28; call +0x13 (to 0x20); add rsp, 0x28; ret
        byte[] nonLeaf =
        [
            0xF3, 0x0F, 0x1E, 0xFA,       // 0x00..0x04 endbr64
            0x48, 0x83, 0xEC, 0x28,       // 0x04..0x08 sub rsp, 0x28 (prolog = 8)
            0xE8, 0x13, 0x00, 0x00, 0x00, // 0x08..0x0D call 0x20
            0x48, 0x83, 0xC4, 0x28,       // 0x0D..0x11 add rsp, 0x28
            0xC3                          // 0x11..0x12 ret
        ];
        // Leaf at RVA 0x0020: endbr64; mov eax, 42; ret
        byte[] leaf = [0xF3, 0x0F, 0x1E, 0xFA, 0xB8, 0x2A, 0x00, 0x00, 0x00, 0xC3];
        nonLeaf.CopyTo(image, 0x0000);
        leaf.CopyTo(image, 0x0020);

        // RUNTIME_FUNCTION at RVA 0x1000
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x1000), 0x0000); // BeginAddress
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x1004), 0x0012); // EndAddress
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x1008), 0x1010); // UnwindInfoAddress

        // UNWIND_INFO at RVA 0x1010
        image[0x1010] = 0x01; // Version 1, Flags 0
        image[0x1011] = 0x08; // SizeOfProlog = 8
        image[0x1012] = 0x01; // CountOfCodes = 1
        image[0x1013] = 0x00; // FrameRegister = 0, FrameOffset = 0
        image[0x1014] = 0x08; // CodeOffset = 8
        image[0x1015] = 0x42; // UWOP_ALLOC_SMALL (2) | OpInfo = (0x28-8)/8 = 4

        byte[] digest = System.Security.Cryptography.SHA256.HashData(image);

        int Cycle()
        {
            nint p = VirtualAlloc(0, 8192, 0x3000, 4);
            if (p == 0) throw new Exception("VirtualAlloc");
            try
            {
                image.CopyTo(new Span<byte>((void*)p, 8192));
                Span<byte> actual = stackalloc byte[32];
                System.Security.Cryptography.SHA256.HashData(new ReadOnlySpan<byte>((void*)p, 8192), actual);
                if (!actual.SequenceEqual(digest)) throw new Exception("hash mismatch");
                if (!VirtualProtect(p, 4096, 0x20, out _) || !FlushInstructionCache(-1, p, 4096)) throw new Exception("seal RX");
                if (!VirtualProtect(p + 4096, 4096, 0x02, out _)) throw new Exception("seal R");
                if (!RtlAddFunctionTable(p + 4096, 1, p)) throw new Exception("RtlAddFunctionTable");
                try
                {
                    return ((delegate* unmanaged<int>)p)();
                }
                finally
                {
                    if (!RtlDeleteFunctionTable(p + 4096)) throw new Exception("RtlDeleteFunctionTable");
                }
            }
            finally
            {
                VirtualFree(p, 0, 0x8000);
            }
        }

        for (int i = 0; i < 20; i++)
            if (Cycle() != 42) throw new Exception("wrong return");

        double[] batches = new double[21];
        for (int i = 0; i < batches.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int j = 0; j < 32; j++)
                if (Cycle() != 42) throw new Exception("wrong return");
            batches[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / 32.0;
        }
        Array.Sort(batches);
        Console.WriteLine($"[Non-leaf PIC1 8192 B + RtlAdd/DeleteFunctionTable] min/median/max us per cycle: {batches[0]:F2} / {batches[10]:F2} / {batches[20]:F2}");
    }

    static int RunIdivOverflow()
    {
        SetErrorMode(0x0003);
        // long CallIdiv(long raxLo, long rdxHi, long divisor)
        byte[] code = [0xF3, 0x0F, 0x1E, 0xFA, 0x48, 0x89, 0xC8, 0x49, 0xF7, 0xF8, 0xC3];
        nint p = VirtualAlloc(0, 4096, 0x3000, 4);
        code.CopyTo(new Span<byte>((void*)p, code.Length));
        VirtualProtect(p, 4096, 0x20, out _);
        FlushInstructionCache(-1, p, 4096);
        // (fx.MaxValue << 16) / 0.5fx (32768)
        long fxMax = long.MaxValue;
        long rdxHi = fxMax >> 48;
        long raxLo = fxMax << 16;
        long res = ((delegate* unmanaged<long, long, long, long>)p)(raxLo, rdxHi, 32768);
        VirtualFree(p, 0, 0x8000);
        return (int)res;
    }

    static void CheckNegativeTies()
    {
        // -2.5fx = -163840, 1.0fx = 65536 -> exact = -2.5; ties-to-even = -2
        // -3.5fx = -229376, 1.0fx = 65536 -> exact = -3.5; ties-to-even = -4
        // Note: in Q48.16, multiplying (-2.5fx * 1.0fx) or dividing (-5fx / 2fx):
        // Naive arithmetic shift (val + 32768) >> 16 vs exact IEEE-like round-to-nearest-even
        static long NaiveRoundShift(Int128 num) => (long)((num + 32768) >> 16);
        static long ExactTiesToEven(Int128 num, long denom)
        {
            bool neg = (num < 0) ^ (denom < 0);
            UInt128 absN = (UInt128)(num < 0 ? -num : num);
            UInt128 absD = (UInt128)(denom < 0 ? -denom : denom);
            UInt128 q = absN / absD;
            UInt128 r = absN % absD;
            UInt128 twiceR = r << 1;
            if (twiceR > absD || (twiceR == absD && (q & 1) != 0))
                q++;
            return neg ? -(long)q : (long)q;
        }

        // -2.5 in Q48.16 integer units? Let's test (-5 * 1.0fx / 2) in raw units = -5 * 65536 / 2 -> -2.5 raw units,
        // and (-7 * 1.0fx / 2) -> -3.5 raw units!
        long r1Exact = ExactTiesToEven((Int128)(-5) * 65536, 2 * 65536);
        long r1Naive = NaiveRoundShift(((Int128)(-5) * 65536) / 2); // -2.5 in shifted scale
        long r2Exact = ExactTiesToEven((Int128)(-7) * 65536, 2 * 65536);
        long r2Naive = NaiveRoundShift(((Int128)(-7) * 65536) / 2); // -3.5 in shifted scale
        Console.WriteLine($"[Negative ties differential] -2.5 raw: exactTiesEven={r1Exact}, naive(+half)>>16={r1Naive}; -3.5 raw: exactTiesEven={r2Exact}, naive(+half)>>16={r2Naive}");
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORY_BASIC_INFORMATION
    {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32")] static extern uint SetErrorMode(uint uMode);
    [DllImport("kernel32")] static extern nint VirtualAlloc(nint p, nuint n, uint type, uint prot);
    [DllImport("kernel32")] static extern bool VirtualProtect(nint p, nuint n, uint prot, out uint old);
    [DllImport("kernel32")] static extern bool FlushInstructionCache(nint process, nint p, nuint n);
    [DllImport("kernel32")] static extern bool VirtualFree(nint p, nuint n, uint type);
    [DllImport("kernel32")] static extern nuint VirtualQuery(nint lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, nuint dwLength);
    [DllImport("kernel32")] static extern bool RtlAddFunctionTable(nint FunctionTable, uint EntryCount, nint BaseAddress);
    [DllImport("kernel32")] static extern bool RtlDeleteFunctionTable(nint FunctionTable);
}
