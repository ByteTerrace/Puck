using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace EmitPe64DirectProbe;

internal static class Program
{
    private static byte[] EmitMinimalPe64Exe()
    {
        const uint fileAlignment = 0x200;
        const uint sectionAlignment = 0x1000;
        const uint textRva = 0x1000;
        const uint rdataRva = 0x2000;
        const uint textFileOff = 0x200;
        const uint rdataFileOff = 0x400;
        const int totalFileSize = 0x600; // 1536 bytes

        byte[] exe = new byte[totalFileSize];
        Span<byte> buf = exe;

        // .rdata layout at RVA 0x2000 (file offset 0x400)
        const uint impDescRva = rdataRva + 0x00; // 40 bytes (2 descriptors)
        const uint iltRva = rdataRva + 0x30;     // 48 bytes (5 funcs + null)
        const uint iatRva = rdataRva + 0x60;     // 48 bytes (5 funcs + null)
        const uint dllNameRva = rdataRva + 0x90; // "kernel32.dll\0"
        const uint hn0Rva = rdataRva + 0xA0;     // GetStdHandle
        const uint hn1Rva = rdataRva + 0xB0;     // WriteFile
        const uint hn2Rva = rdataRva + 0xBE;     // VirtualAlloc
        const uint hn3Rva = rdataRva + 0xCE;     // VirtualProtect
        const uint hn4Rva = rdataRva + 0xE0;     // ExitProcess
        const uint msgRva = rdataRva + 0xF0;     // "puck-stub: ok\n" (14 bytes)
        const uint payloadRva = rdataRva + 0x100;// mov eax, 42; ret (6 bytes)

        void WriteHintName(uint rva, string name)
        {
            int off = (int)(rdataFileOff + (rva - rdataRva));
            BinaryPrimitives.WriteUInt16LittleEndian(exe.AsSpan(off, 2), 0);
            Encoding.ASCII.GetBytes(name, exe.AsSpan(off + 2));
        }

        // IMAGE_IMPORT_DESCRIPTOR[0]
        int impOff = (int)rdataFileOff;
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(impOff + 0, 4), iltRva);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(impOff + 12, 4), dllNameRva);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(impOff + 16, 4), iatRva);

        // ILT + IAT
        uint[] hintRvas = [hn0Rva, hn1Rva, hn2Rva, hn3Rva, hn4Rva];
        for (int i = 0; i < hintRvas.Length; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice((int)(rdataFileOff + 0x30 + i * 8), 8), hintRvas[i]);
            BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice((int)(rdataFileOff + 0x60 + i * 8), 8), hintRvas[i]);
        }

        Encoding.ASCII.GetBytes("kernel32.dll\0", buf.Slice((int)(rdataFileOff + (dllNameRva - rdataRva))));
        WriteHintName(hn0Rva, "GetStdHandle\0");
        WriteHintName(hn1Rva, "WriteFile\0");
        WriteHintName(hn2Rva, "VirtualAlloc\0");
        WriteHintName(hn3Rva, "VirtualProtect\0");
        WriteHintName(hn4Rva, "ExitProcess\0");
        byte[] msgBytes = "puck-stub: ok\n"u8.ToArray();
        msgBytes.CopyTo(buf.Slice((int)(rdataFileOff + (msgRva - rdataRva))));
        byte[] payloadBytes = [0xB8, 42, 0x00, 0x00, 0x00, 0xC3]; // mov eax, 42; ret
        payloadBytes.CopyTo(buf.Slice((int)(rdataFileOff + (payloadRva - rdataRva))));

        // .text machine code at RVA 0x1000 (file offset 0x200), Win64 ABI
        var code = new List<byte>(128);
        void Emit(params byte[] b) => code.AddRange(b);
        void EmitRipDisp32(uint targetRva)
        {
            int disp = checked((int)targetRva - (int)(textRva + code.Count + 4));
            Span<byte> d = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(d, disp);
            code.AddRange(d.ToArray());
        }

        Emit(0x53);                                     // push rbx
        Emit(0x48, 0x83, 0xEC, 0x30);                   // sub rsp, 0x30

        // GetStdHandle(-11)
        Emit(0xB9, 0xF5, 0xFF, 0xFF, 0xFF);             // mov ecx, -11
        Emit(0xFF, 0x15); EmitRipDisp32(iatRva + 0);    // call [IAT GetStdHandle]

        // WriteFile(h, msg, 14, &written, null)
        Emit(0x48, 0x89, 0xC1);                         // mov rcx, rax
        Emit(0x48, 0x8D, 0x15); EmitRipDisp32(msgRva);  // lea rdx, [rip + msg]
        Emit(0x41, 0xB8, 0x0E, 0x00, 0x00, 0x00);       // mov r8d, 14
        Emit(0x4C, 0x8D, 0x4C, 0x24, 0x28);             // lea r9, [rsp+0x28]
        Emit(0x48, 0xC7, 0x44, 0x24, 0x20, 0, 0, 0, 0); // mov qword ptr [rsp+0x20], 0
        Emit(0xFF, 0x15); EmitRipDisp32(iatRva + 8);    // call [IAT WriteFile]

        // buf = VirtualAlloc(null, 4096, 0x3000, PAGE_READWRITE=4)
        Emit(0x31, 0xC9);                               // xor ecx, ecx
        Emit(0xBA, 0x00, 0x10, 0x00, 0x00);             // mov edx, 4096
        Emit(0x41, 0xB8, 0x00, 0x30, 0x00, 0x00);       // mov r8d, 0x3000
        Emit(0x41, 0xB9, 0x04, 0x00, 0x00, 0x00);       // mov r9d, 4
        Emit(0xFF, 0x15); EmitRipDisp32(iatRva + 16);   // call [IAT VirtualAlloc]
        Emit(0x48, 0x89, 0xC3);                         // mov rbx, rax

        // Copy 6-byte payload into RW page
        Emit(0x48, 0x8B, 0x05); EmitRipDisp32(payloadRva); // mov rax, [rip + payload]
        Emit(0x48, 0x89, 0x03);                            // mov [rbx], rax

        // VirtualProtect(buf, 4096, PAGE_EXECUTE_READ=0x20, &oldProt)
        Emit(0x48, 0x89, 0xD9);                         // mov rcx, rbx
        Emit(0xBA, 0x00, 0x10, 0x00, 0x00);             // mov edx, 4096
        Emit(0x41, 0xB8, 0x20, 0x00, 0x00, 0x00);       // mov r8d, 0x20
        Emit(0x4C, 0x8D, 0x4C, 0x24, 0x28);             // lea r9, [rsp+0x28]
        Emit(0xFF, 0x15); EmitRipDisp32(iatRva + 24);   // call [IAT VirtualProtect]

        // Call mapped payload and pass return code to ExitProcess
        Emit(0xFF, 0xD3);                               // call rbx
        Emit(0x89, 0xC1);                               // mov ecx, eax
        Emit(0xFF, 0x15); EmitRipDisp32(iatRva + 32);   // call [IAT ExitProcess]
        Emit(0x48, 0x83, 0xC4, 0x30, 0x5B, 0xC3);       // add rsp, 0x30; pop rbx; ret

        code.CopyTo(exe, (int)textFileOff);

        // DOS Header
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(0x00, 2), 0x5A4D); // MZ
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(0x3C, 4), 0x40);   // e_lfanew

        // PE Signature
        buf[0x40] = (byte)'P'; buf[0x41] = (byte)'E';

        // COFF Header (0x44, 20 bytes)
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(0x44, 2), 0x8664); // AMD64
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(0x46, 2), 2);      // NumberOfSections
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(0x54, 2), 0x00F0); // SizeOfOptionalHeader
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(0x56, 2), 0x0022); // EXECUTABLE | LARGE_ADDRESS_AWARE

        // Optional Header PE32+ (0x58, 240 bytes)
        const int opt = 0x58;
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(opt + 0, 2), 0x020B); // PE32+
        buf[opt + 2] = 1; // MajorLinkerVersion
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 4, 4), fileAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 8, 4), fileAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 16, 4), textRva); // AddressOfEntryPoint
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 20, 4), textRva); // BaseOfCode
        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(opt + 24, 8), 0x0000000140000000UL); // ImageBase
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 32, 4), sectionAlignment);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 36, 4), fileAlignment);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(opt + 40, 2), 6); // MajorOS
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(opt + 48, 2), 6); // MajorSubsys
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 56, 4), 0x3000); // SizeOfImage
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 60, 4), fileAlignment); // SizeOfHeaders
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(opt + 68, 2), 3); // Windows CUI
        BinaryPrimitives.WriteUInt16LittleEndian(buf.Slice(opt + 70, 2), 0x8160); // HighEntropy|DynamicBase|NX|TSA
        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(opt + 72, 8), 0x100000);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(opt + 80, 8), 0x1000);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(opt + 88, 8), 0x100000);
        BinaryPrimitives.WriteUInt64LittleEndian(buf.Slice(opt + 96, 8), 0x1000);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 108, 4), 16); // NumberOfRvaAndSizes

        // DataDirectory[1] = Import Table, DataDirectory[12] = IAT (DataDirectory starts at opt + 112)
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 112 + 1 * 8 + 0, 4), impDescRva);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 112 + 1 * 8 + 4, 4), 40);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 112 + 12 * 8 + 0, 4), iatRva);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.Slice(opt + 112 + 12 * 8 + 4, 4), 48);

        // Section Headers at 0x148 (2 * 40 bytes)
        void WriteSection(int idx, string name, uint vsize, uint rva, uint rawSize, uint rawPtr, uint chars)
        {
            int off = 0x148 + idx * 40;
            Encoding.ASCII.GetBytes(name, exe.AsSpan(off, 8));
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(off + 8, 4), vsize);
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(off + 12, 4), rva);
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(off + 16, 4), rawSize);
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(off + 20, 4), rawPtr);
            BinaryPrimitives.WriteUInt32LittleEndian(exe.AsSpan(off + 36, 4), chars);
        }

        WriteSection(0, ".text", (uint)code.Count, textRva, fileAlignment, textFileOff, 0x60000020);
        WriteSection(1, ".rdata", 0x110, rdataRva, fileAlignment, rdataFileOff, 0x40000040);

        return exe;
    }

    public static int Main()
    {
        // Warmup emit
        _ = EmitMinimalPe64Exe();

        const int emitRuns = 200;
        double[] emitUs = new double[emitRuns];
        byte[] peBytes = [];
        for (int i = 0; i < emitRuns; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            peBytes = EmitMinimalPe64Exe();
            long t1 = Stopwatch.GetTimestamp();
            emitUs[i] = (t1 - t0) * 1_000_000.0 / Stopwatch.Frequency;
        }
        Array.Sort(emitUs);

        string exePath = Path.Combine(AppContext.BaseDirectory, "puck-stub-probe.exe");
        File.WriteAllBytes(exePath, peBytes);

        try
        {
            double[] runMs = new double[20];
            string firstStdout = "";
            int firstExit = -1;

            for (int i = 0; i < runMs.Length; i++)
            {
                var psi = new ProcessStartInfo(exePath)
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                long t0 = Stopwatch.GetTimestamp();
                using var proc = Process.Start(psi)!;
                string stdout = proc.StandardOutput.ReadToEnd();
                proc.WaitForExit();
                long t1 = Stopwatch.GetTimestamp();

                if (stdout.Replace("\r\n", "\n") != "puck-stub: ok\n" || proc.ExitCode != 42)
                    throw new Exception($"Run {i} failed: exit={proc.ExitCode}, stdout={stdout}");

                if (i == 0) { firstStdout = stdout.TrimEnd(); firstExit = proc.ExitCode; }
                runMs[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
            }

            double coldMs = runMs[0];
            Array.Sort(runMs);
            double medianMs = runMs[runMs.Length / 2];

            Console.WriteLine($"probe=emit-pe64-direct status=PASS os={RuntimeInformation.OSDescription}");
            Console.WriteLine($"pe64_size_bytes={peBytes.Length} imports=kernel32.dll(GetStdHandle,WriteFile,VirtualAlloc,VirtualProtect,ExitProcess) relocs=0");
            Console.WriteLine($"emit_us_200 median={emitUs[emitRuns / 2]:F2} min={emitUs[0]:F2} max={emitUs[^1]:F2}");
            Console.WriteLine($"exec_check=PASS stdout=\"{firstStdout}\" exit_code={firstExit}");
            Console.WriteLine($"exec_ms_20 cold={coldMs:F2} median={medianMs:F2} min={runMs[0]:F2} max={runMs[^1]:F2}");
            return 0;
        }
        finally
        {
            if (File.Exists(exePath)) File.Delete(exePath);
        }
    }
}
