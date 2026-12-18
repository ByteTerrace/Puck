using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Executables;

namespace Puck.Laws;

/// <summary>
/// The ELF64 writer (P2, spec/release.md §5, choice 13): a hand-built ExecutableImage, the shape the compiler will give
/// the stub, becomes a dynamic ELF64 that runs on Linux through ld.so with no linker, writes a line through libc,
/// dlopens libvulkan.so.1 and calls vkEnumerateInstanceVersion, and shows every listed property to readelf; malformed
/// images are refused with a stated reason.
/// </summary>
public static class ElfLaws {
    const string Line = "hello from an emitted ELF64\n";

    /// <summary>x86-64 code with its RIP-relative fixups, written by hand (Intel SDM vol. 2 encodings).</summary>
    sealed class Code {
        public readonly List<byte> Bytes = [];
        public readonly List<Rel32Fixup> Fixups = [];
        readonly List<(int At, string Label)> jumps = [];
        readonly Dictionary<string, int> labels = [];

        public void Emit(params byte[] b) => Bytes.AddRange(b);

        /// <summary>An instruction whose last four bytes are a RIP-relative displacement to a target.</summary>
        public void Rip(byte[] opcode, FixupTarget target, uint offset) {
            Bytes.AddRange(opcode);
            var at = (uint)Bytes.Count;
            Bytes.AddRange([0, 0, 0, 0]);
            Fixups.Add(new Rel32Fixup(at, at + 4, target, offset));
        }

        public void Call(int import) => Rip([0xFF, 0x15], FixupTarget.Import, (uint)(8 * import));      // call [rip + slot]
        public void Jcc(byte cc, string label) {
            Emit(0x0F, cc);
            jumps.Add((Bytes.Count, label));
            Emit(0, 0, 0, 0);
        }
        public void Label(string name) => labels[name] = Bytes.Count;

        public byte[] Done() {
            foreach (var (at, label) in jumps) {
                BitConverter.GetBytes(labels[label] - (at + 4)).CopyTo(CollectionsMarshal.AsSpan(Bytes)[at..]);
            }
            return [.. Bytes];
        }
    }

    const int Write = 0, Exit = 1, Dlopen = 2, Dlsym = 3;

    /// <summary>The probe: write(1, line), h = dlopen("libvulkan.so.1", RTLD_NOW), gipa = dlsym(h,
    /// "vkGetInstanceProcAddr"), f = gipa(NULL, "vkEnumerateInstanceVersion"), f(&version) == VK_SUCCESS, write the
    /// four version bytes, exit(0); any failure exits 1.</summary>
    public static ExecutableImage Hello() {
        var ro = new List<byte>();
        uint Str(string s) {
            var at = (uint)ro.Count;
            ro.AddRange(Encoding.ASCII.GetBytes(s));
            ro.Add(0);
            return at;
        }
        var line = Str(Line);
        var lib = Str("libvulkan.so.1");
        var gipa = Str("vkGetInstanceProcAddr");
        var version = Str("vkEnumerateInstanceVersion");
        var c = new Code();
        c.Emit(0x48, 0x83, 0xE4, 0xF0);                                     // and rsp, -16
        c.Emit(0xBF, 1, 0, 0, 0);                                           // mov edi, 1
        c.Rip([0x48, 0x8D, 0x35], FixupTarget.ReadOnly, line);              // lea rsi, [line]
        c.Emit(0xBA, (byte)Line.Length, 0, 0, 0);                           // mov edx, length
        c.Call(Write);
        c.Rip([0x48, 0x8D, 0x3D], FixupTarget.ReadOnly, lib);               // lea rdi, ["libvulkan.so.1"]
        c.Emit(0xBE, 2, 0, 0, 0);                                           // mov esi, RTLD_NOW
        c.Call(Dlopen);
        c.Emit(0x48, 0x85, 0xC0);                                           // test rax, rax
        c.Jcc(0x84, "fail");                                                // jz fail
        c.Emit(0x48, 0x89, 0xC7);                                           // mov rdi, rax
        c.Rip([0x48, 0x8D, 0x35], FixupTarget.ReadOnly, gipa);              // lea rsi, ["vkGetInstanceProcAddr"]
        c.Call(Dlsym);
        c.Emit(0x48, 0x85, 0xC0);
        c.Jcc(0x84, "fail");
        c.Emit(0x31, 0xFF);                                                 // xor edi, edi
        c.Rip([0x48, 0x8D, 0x35], FixupTarget.ReadOnly, version);           // lea rsi, ["vkEnumerateInstanceVersion"]
        c.Emit(0xFF, 0xD0);                                                 // call rax
        c.Emit(0x48, 0x85, 0xC0);
        c.Jcc(0x84, "fail");
        c.Rip([0x48, 0x8D, 0x3D], FixupTarget.Data, 0);                     // lea rdi, [version]
        c.Emit(0xFF, 0xD0);                                                 // call rax
        c.Emit(0x85, 0xC0);                                                 // test eax, eax
        c.Jcc(0x85, "fail");                                                // jnz fail
        c.Emit(0xBF, 1, 0, 0, 0);                                           // mov edi, 1
        c.Rip([0x48, 0x8D, 0x35], FixupTarget.Data, 0);                     // lea rsi, [version]
        c.Emit(0xBA, 4, 0, 0, 0);                                           // mov edx, 4
        c.Call(Write);
        c.Emit(0x31, 0xFF);                                                 // xor edi, edi
        c.Call(Exit);
        c.Label("fail");
        c.Emit(0xBF, 1, 0, 0, 0);                                           // mov edi, 1
        c.Call(Exit);
        var text = c.Done();
        return new ExecutableImage(ExecutablePlatform.Linux, text, ro.ToArray(), new byte[16],
            [new("libc.so.6", "write", "GLIBC_2.2.5"), new("libc.so.6", "exit", "GLIBC_2.2.5"), new("libc.so.6", "dlopen", "GLIBC_2.34"), new("libc.so.6", "dlsym", "GLIBC_2.34")],
            c.Fixups, 0, []);
    }

    static string WriteFile(byte[] elf) {
        var dir = Path.Combine(Path.GetTempPath(), $"puck-elf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "hello");
        File.WriteAllBytes(path, elf);
        if (!OperatingSystem.IsWindows()) {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return path;
    }

    static (int Exit, byte[] Stdout, string Stderr) Run(string path, params string[] args) {
        var start = new ProcessStartInfo(path) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) {
            start.ArgumentList.Add(a);
        }
        using var p = Process.Start(start)!;
        using var output = new MemoryStream();
        var err = p.StandardError.ReadToEndAsync();
        p.StandardOutput.BaseStream.CopyTo(output);
        p.WaitForExit();
        return (p.ExitCode, output.ToArray(), err.Result);
    }

    static void LinuxOnly() {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64) {
            throw new LawFailure("not run: the emitted ELF64 runs on x86-64 Linux only");
        }
    }

    [Law("elf/hello-runs")]
    public static unsafe void HelloRuns() {
        LinuxOnly();
        if (!NativeLibrary.TryLoad("libvulkan.so.1", out var vk)) {
            throw new LawFailure("not run: libvulkan.so.1 is not installed, so the image would exit 1 by design");
        }
        var gipa = (delegate* unmanaged<nint, byte*, nint>)NativeLibrary.GetExport(vk, "vkGetInstanceProcAddr");
        uint want;
        fixed (byte* name = "vkEnumerateInstanceVersion\0"u8) {
            Assert.Equal(0, ((delegate* unmanaged<uint*, int>)gipa(0, name))(&want), "vkEnumerateInstanceVersion in this process");
        }
        var path = WriteFile(ElfWriter.Write(Hello()));
        try {
            var (exit, stdout, stderr) = Run(path);
            Assert.Equal(0, exit, $"the image's exit status (stderr: {stderr.Trim()})");
            Assert.Equal(Line.Length + 4, stdout.Length, "bytes the image wrote: the line, then the four version bytes");
            Assert.Equal(Line, Encoding.ASCII.GetString(stdout, 0, Line.Length), "the line it wrote through libc write");
            var got = BitConverter.ToUInt32(stdout, Line.Length);
            Assert.Equal(want, got, $"the instance version it read from libvulkan.so.1 ({got >> 22}.{(got >> 12) & 0x3FF}.{got & 0xFFF})");
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Law("elf/readelf")]
    public static void Readelf() {
        LinuxOnly();
        var readelf = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Select(d => Path.Combine(d, "readelf")).FirstOrDefault(File.Exists)
            ?? throw new LawFailure("not run: readelf not found (binutils)");
        var elf = ElfWriter.Write(Hello());
        Assert.Bytes(elf, ElfWriter.Write(Hello()), "the image written twice");
        var path = WriteFile(elf);
        try {
            var (exit, raw, err) = Run(readelf, "-W", "-h", "-l", "-d", "-r", "-s", "-D", path);
            Assert.Equal(0, exit, $"readelf's exit status ({err.Trim()})");
            var o = Encoding.UTF8.GetString(raw);
            Assert.True(err.Trim().Length == 0, $"readelf warns about nothing: {err.Trim()}");
            void Has(string pattern, string what) => Assert.True(System.Text.RegularExpressions.Regex.IsMatch(o, pattern, System.Text.RegularExpressions.RegexOptions.Multiline), $"readelf shows {what} (/{pattern}/):\n{o}");
            Has(@"Type:\s+DYN \(Position-Independent Executable file\)", "ET_DYN, a position-independent executable");
            Has(@"Machine:\s+Advanced Micro Devices X86-64", "x86-64");
            Has(@"\[Requesting program interpreter: /lib64/ld-linux-x86-64\.so\.2\]", "PT_INTERP /lib64/ld-linux-x86-64.so.2");
            Has(@"\(NEEDED\)\s+Shared library: \[libc\.so\.6\]", "DT_NEEDED libc.so.6");
            Has(@"\(BIND_NOW\)", "DT_BIND_NOW");
            Has(@"\(FLAGS\)\s+BIND_NOW", "DT_FLAGS BIND_NOW");
            Has(@"\(FLAGS_1\)\s+Flags: NOW PIE", "DT_FLAGS_1 NOW PIE");
            Has(@"\(VERNEED\)", "DT_VERNEED");
            Has(@"\(VERSYM\)", "DT_VERSYM");
            Has(@"dlopen@GLIBC_2\.34", "dlopen's version need GLIBC_2.34");
            Has(@"dlsym@GLIBC_2\.34", "dlsym's version need GLIBC_2.34");
            Has(@"write@GLIBC_2\.2\.5", "write's version need GLIBC_2.2.5");
            Has(@"^\s+GNU_RELRO\s", "PT_GNU_RELRO");
            Has(@"^\s+GNU_STACK\s+(\S+\s+){5}RW\s", "a non-executable PT_GNU_STACK (RW)");
            Has(@"^\s+LOAD\s+(\S+\s+){5}R\s+0x1000$", "a read-only PT_LOAD");
            Has(@"^\s+LOAD\s+(\S+\s+){5}R E\s+0x1000$", "a read-execute PT_LOAD");
            Has(@"^\s+LOAD\s+(\S+\s+){5}RW\s+0x1000$", "a read-write PT_LOAD");
            var loads = System.Text.RegularExpressions.Regex.Matches(o, @"^\s+LOAD\s", System.Text.RegularExpressions.RegexOptions.Multiline).Count;
            Assert.Equal(3, loads, "PT_LOAD segments (R, RX, RW, none both writable and executable)");
            var globDat = System.Text.RegularExpressions.Regex.Matches(o, @"R_X86_64_GLOB_DAT").Count;
            Assert.Equal(4, globDat, "R_X86_64_GLOB_DAT relocations, one per import slot");
            Assert.True(!System.Text.RegularExpressions.Regex.IsMatch(o, @"^\s+LOAD\s+(\S+\s+){5}RWE", System.Text.RegularExpressions.RegexOptions.Multiline), "no PT_LOAD is writable and executable");
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    /// <summary>An image whose code does one forbidden thing, then exits 0 if the system let it.</summary>
    static ExecutableImage Probe(Action<Code> forbidden) {
        var c = new Code();
        c.Emit(0x48, 0x83, 0xE4, 0xF0);                                     // and rsp, -16
        forbidden(c);
        c.Emit(0x31, 0xFF);                                                 // xor edi, edi
        c.Call(0);                                                          // exit(0)
        return new ExecutableImage(ExecutablePlatform.Linux, c.Done(), new byte[16], new byte[16], [new("libc.so.6", "exit", "GLIBC_2.2.5"), new("libc.so.6", "write", "GLIBC_2.2.5")], c.Fixups, 0, []);
    }

    static void KilledBySegv(ExecutableImage image, string what) {
        LinuxOnly();
        var path = WriteFile(ElfWriter.Write(image));
        try {
            // through sh with core dumps off, so the intended faults leave no core files or coredump records
            var (exit, _, _) = Run("/bin/sh", "-c", "ulimit -c 0; exec \"$0\"", path);
            Assert.Equal(128 + 11, exit, $"{what}: the exit status (139 is SIGSEGV; 0 means the system allowed it)");
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    /// <summary>PT_GNU_RELRO with BIND_NOW: once ld.so has bound the GOT, a store to a slot faults.</summary>
    [Law("elf/relro-holds")]
    public static void RelroHolds() => KilledBySegv(Probe(c => {
        c.Rip([0x48, 0x8D, 0x05], FixupTarget.Import, 8);                   // lea rax, [slot 1] (write's; exit's stays bound)
        c.Emit(0x48, 0xC7, 0x00, 0, 0, 0, 0);                               // mov qword [rax], 0
    }), "storing into a bound GOT slot");

    /// <summary>PT_GNU_STACK without X: a ret pushed on the stack and called faults.</summary>
    [Law("elf/stack-not-executable")]
    public static void StackNotExecutable() => KilledBySegv(Probe(c => {
        c.Emit(0x6A, 0xC3);                                                 // push 0xc3 (a ret at [rsp])
        c.Emit(0xFF, 0xD4);                                                 // call rsp
        c.Emit(0x48, 0x83, 0xEC, 0x08);                                     // sub rsp, 8 (realign for the call)
    }), "calling code on the stack");

    static ExecutableImage Bad(Func<ExecutableImage, ExecutableImage> change) => change(Hello());

    static readonly (string Name, string Code, Func<ExecutableImage> Image)[] Refusals = [
        ("platform", "REL40", () => Bad(i => i with { Platform = ExecutablePlatform.Windows })),
        ("empty-text", "REL41", () => Bad(i => i with { Text = Array.Empty<byte>(), Fixups = [], EntryOffset = 0 })),
        ("entry", "REL41", () => Bad(i => i with { EntryOffset = (uint)i.Text.Length })),
        ("import-name", "REL42", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("libc.so.6", "dl sym", "GLIBC_2.34")] })),
        ("library-name", "REL42", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("", "dlsym", "GLIBC_2.34")] })),
        ("duplicate-import", "REL43", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("libc.so.6", "write", "GLIBC_2.2.5")] })),
        ("version", "REL44", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("libc.so.6", "dlsym", "")] })),
        ("fixup-range", "REL45", () => Bad(i => i with { Fixups = [.. i.Fixups, new((uint)i.Text.Length - 2, (uint)i.Text.Length + 2, FixupTarget.Data, 0)] })),
        ("fixup-next", "REL45", () => Bad(i => i with { Fixups = [i.Fixups[0] with { NextInstruction = i.Fixups[0].At + 9 }, .. i.Fixups.Skip(1)] })),
        ("fixup-overlap", "REL46", () => Bad(i => i with { Fixups = [.. i.Fixups, i.Fixups[0] with { At = i.Fixups[0].At + 2, NextInstruction = i.Fixups[0].At + 6 }] })),
        ("fixup-target", "REL47", () => Bad(i => i with { Fixups = [i.Fixups[0] with { TargetOffset = (uint)i.ReadOnly.Length }, .. i.Fixups.Skip(1)] })),
        ("import-slot", "REL47", () => Bad(i => i with { Fixups = [.. i.Fixups.Select(f => f.Target == FixupTarget.Import ? f with { TargetOffset = 32 } : f)] })),
        ("import-slot-alignment", "REL47", () => Bad(i => i with { Fixups = [.. i.Fixups.Select(f => f.Target == FixupTarget.Import ? f with { TargetOffset = 4 } : f)] })),
        ("empty-data-target", "REL47", () => Bad(i => i with { Data = Array.Empty<byte>() })),
    ];

    [LawSource]
    public static IEnumerable<Law> Refused() {
        foreach (var (name, code, image) in Refusals) {
            yield return new Law($"elf/refuse-{name}", () => Assert.Refuses(code, () => ElfWriter.Write(image()), $"an image with a bad {name}"));
        }
    }
}
