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

        /// <summary>call rel32 to a label in this code.</summary>
        public void CallLabel(string label) {
            Emit(0xE8);
            jumps.Add((Bytes.Count, label));
            Emit(0, 0, 0, 0);
        }

        readonly List<(int At, string Label, byte[] Opcode)> codeRefs = [];
        /// <summary>An instruction whose displacement points at a label of this code (lea of a callback).</summary>
        public void RipLabel(byte[] opcode, string label) {
            Bytes.AddRange(opcode);
            codeRefs.Add((Bytes.Count, label, opcode));
            Emit(0, 0, 0, 0);
        }

        public readonly List<ExecutableSymbol> Symbols = [];
        (string Name, int Start, FrameKind Frame, List<uint> Epilogues)? open;

        /// <summary>Starts a function; an Rbp function gets its prologue, push rbp; mov rbp, rsp.</summary>
        public void Function(string name, FrameKind frame) {
            End();
            Label(name);
            open = (name, Bytes.Count, frame, []);
            if (frame == FrameKind.Rbp) {
                Emit(0x55, 0x48, 0x89, 0xE5);
            }
        }

        /// <summary>pop rbp; ret for an Rbp function (recording the epilogue), ret for a leaf.</summary>
        public void Return() {
            if (open!.Value.Frame == FrameKind.Rbp) {
                Emit(0x5D);
                open.Value.Epilogues.Add((uint)(Bytes.Count - open.Value.Start));
            }
            Emit(0xC3);
        }

        void End() {
            if (open is { } f) {
                Symbols.Add(new ExecutableSymbol(f.Name, (uint)f.Start, (uint)(Bytes.Count - f.Start), f.Frame, f.Frame == FrameKind.Rbp ? f.Epilogues : null));
                open = null;
            }
        }

        public byte[] Done() {
            End();
            foreach (var (at, label) in jumps) {
                BitConverter.GetBytes(labels[label] - (at + 4)).CopyTo(CollectionsMarshal.AsSpan(Bytes)[at..]);
            }
            foreach (var (at, label, _) in codeRefs) {
                Fixups.Add(new Rel32Fixup((uint)at, (uint)at + 4, FixupTarget.Text, (uint)labels[label]));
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

    // The same inputs on every host, including hosts that cannot execute ELF. An intentional layout change
    // updates these content names after comparing the two products across hosts.
    [Law("elf/image-digests")]
    public static void ImageDigests() {
        Assert.Equal("a76ceaff5e203ea2177d540bf1c0bf247d8a15c1c401c1ed37545d2ba10f73ec",
            Formats.Digest.Of(ElfWriter.Write(Hello())).ToString(), "hello ELF SHA-256");
        Assert.Equal("6141df0740b47c086dca7c697d8eb3fc3d6f2a705b962bbad1c9d4e477eebf73",
            Formats.Digest.Of(ElfWriter.Write(Traced())).ToString(), "traced ELF SHA-256");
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
            Has(@"\(DEBUG\)", "DT_DEBUG, through which gdb finds the loaded libraries");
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

    [Law("elf/empty-data")]
    public static void EmptyData() {
        // This image calls exit(0) through its import slot. No fixup needs a writable data section.
        var image = Probe(_ => { }) with { Data = ReadOnlyMemory<byte>.Empty };
        var elf = ElfWriter.Write(image);
        Assert.Bytes(elf, ElfWriter.Write(image), "an image without .data written twice");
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

    const int Elements = 65536, Rounds = 40;

    /// <summary>
    /// An image with symbols and frames: _start (entry) calls outer, outer calls inner, inner fills an array and sorts
    /// it with libc's qsort 40 times, and qsort calls back into compare (a leaf). A stop in compare has a stack that
    /// runs ours, libc's, then ours again: compare, qsort's frames, inner, outer, _start.
    /// </summary>
    public static ExecutableImage Traced() {
        const int Qsort = 0, ExitSlot = 1;
        var c = new Code();
        c.Function("_start", FrameKind.Entry);
        c.Emit(0x31, 0xED);                                                 // xor ebp, ebp (the outermost frame)
        c.Emit(0x48, 0x83, 0xE4, 0xF0);                                     // and rsp, -16
        c.CallLabel("outer");
        c.Emit(0x31, 0xFF);                                                 // xor edi, edi
        c.Call(ExitSlot);                                                   // exit(0)
        c.Function("outer", FrameKind.Rbp);
        c.CallLabel("inner");
        c.Return();
        c.Function("inner", FrameKind.Rbp);
        c.Rip([0xC7, 0x05], FixupTarget.Data, 0);                           // mov dword [rounds], Rounds
        c.Fixups[^1] = c.Fixups[^1] with { NextInstruction = c.Fixups[^1].At + 8 };
        c.Emit(BitConverter.GetBytes(Rounds));
        c.Label("round");
        c.Rip([0x48, 0x8D, 0x3D], FixupTarget.Data, 16);                    // lea rdi, [array]
        c.Emit(0xB9);                                                       // mov ecx, Elements
        c.Emit(BitConverter.GetBytes(Elements));
        c.Label("fill");
        c.Emit(0x89, 0x0F);                                                 // mov [rdi], ecx (descending)
        c.Emit(0x48, 0x83, 0xC7, 0x04);                                     // add rdi, 4
        c.Emit(0xFF, 0xC9);                                                 // dec ecx
        c.Jcc(0x85, "fill");                                                // jnz fill
        c.Rip([0x48, 0x8D, 0x3D], FixupTarget.Data, 16);                    // lea rdi, [array]
        c.Emit(0xBE);                                                       // mov esi, Elements
        c.Emit(BitConverter.GetBytes(Elements));
        c.Emit(0xBA, 4, 0, 0, 0);                                           // mov edx, 4
        c.RipLabel([0x48, 0x8D, 0x0D], "compare");                          // lea rcx, [compare]
        c.Call(Qsort);
        c.Rip([0xFF, 0x0D], FixupTarget.Data, 0);                           // dec dword [rounds]
        c.Jcc(0x85, "round");                                               // jnz round
        c.Return();
        c.Function("compare", FrameKind.Leaf);
        c.Emit(0x8B, 0x07);                                                 // mov eax, [rdi]
        c.Emit(0x2B, 0x06);                                                 // sub eax, [rsi]
        c.Return();
        var text = c.Done();
        return new ExecutableImage(ExecutablePlatform.Linux, text, new byte[16], new byte[16 + 4 * Elements],
            [new("libc.so.6", "qsort", "GLIBC_2.2.5"), new("libc.so.6", "exit", "GLIBC_2.2.5")], c.Fixups, 0, [], Symbols: c.Symbols);
    }

    static string Tool(string name) => (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':').Select(d => Path.Combine(d, name)).FirstOrDefault(File.Exists)
        ?? throw new LawFailure($"not run: {name} not found");

    static string Text(byte[] b) => Encoding.UTF8.GetString(b);

    [Law("elf/traced-runs")]
    public static void TracedRuns() {
        LinuxOnly();
        var path = WriteFile(ElfWriter.Write(Traced()));
        try {
            var (exit, _, err) = Run(path);
            Assert.Equal(0, exit, $"the traced image's exit status ({err.Trim()})");
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Law("elf/sections")]
    public static void Sections() {
        LinuxOnly();
        var readelf = Tool("readelf");
        var path = WriteFile(ElfWriter.Write(Traced()));
        try {
            var (exit, raw, err) = Run(readelf, "-W", "-S", "-l", "-s", "--debug-dump=frames", path);
            Assert.Equal(0, exit, $"readelf's exit status ({err.Trim()})");
            Assert.True(err.Trim().Length == 0, $"readelf warns about nothing: {err.Trim()}");
            var o = Text(raw);
            foreach (var s in new[] { ".interp", ".hash", ".dynsym", ".dynstr", ".gnu.version", ".gnu.version_r", ".rela.dyn", ".eh_frame_hdr", ".eh_frame", ".rodata", ".text", ".dynamic", ".got", ".data", ".symtab", ".strtab", ".shstrtab" }) {
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(o, $@"\]\s+{System.Text.RegularExpressions.Regex.Escape(s)}\s"), $"readelf -S lists {s}:\n{o}");
            }
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(o, @"\.text\s+PROGBITS\s+\S+\s+\S+\s+\S+\s+00\s+AX\s"), $".text is allocated and executable:\n{o}");
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(o, @"^\s+GNU_EH_FRAME\s", System.Text.RegularExpressions.RegexOptions.Multiline), $"PT_GNU_EH_FRAME locates .eh_frame_hdr:\n{o}");
            foreach (var f in new[] { "_start", "outer", "inner", "compare" }) {
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(o, $@"FUNC\s+LOCAL\s+DEFAULT\s+\d+\s+{f}$", System.Text.RegularExpressions.RegexOptions.Multiline), $".symtab holds the function {f}:\n{o}");
            }
            // the CFI: one CIE, an FDE per function, the rbp frame's rules (DWARF 5 §6.4, LSB's .eh_frame)
            Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(o, @" FDE cie=").Count, "FDEs in .eh_frame, one per function");
            foreach (var rule in new[] { "DW_CFA_undefined: r16 \\(rip\\)", "DW_CFA_def_cfa_offset: 16", "DW_CFA_offset: r6 \\(rbp\\) at cfa-16", "DW_CFA_def_cfa_register: r6 \\(rbp\\)", "DW_CFA_remember_state", "DW_CFA_def_cfa: r7 \\(rsp\\) ofs 8", "DW_CFA_restore_state" }) {
                Assert.True(System.Text.RegularExpressions.Regex.IsMatch(o, rule), $".eh_frame states {rule}:\n{o}");
            }
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    /// <summary>
    /// A stack, innermost first, as (function, library) pairs, must run ours, libc's, ours: compare named in the
    /// image, then one or more frames in libc.so.6 (stripped libc names only its exports, so its internal sort frames
    /// may be unnamed), then inner, outer and _start, each named in the image.
    /// </summary>
    static bool OursLibcOurs(List<(string Name, string Dso)> frames, string image) {
        bool Ours(int i, string name) => frames[i].Name == name && frames[i].Dso.EndsWith(image, StringComparison.Ordinal);
        return frames.Count >= 5 && Ours(0, "compare") && Ours(frames.Count - 3, "inner") && Ours(frames.Count - 2, "outer") && Ours(frames.Count - 1, "_start")
            && frames[1..^3].All(f => f.Dso.EndsWith("libc.so.6", StringComparison.Ordinal) || f.Dso == "inlined");   // perf lists libc's inlined frames as "inlined"
    }

    [Law("elf/gdb-backtrace")]
    public static void GdbBacktrace() {
        LinuxOnly();
        var gdb = Tool("gdb");
        var path = WriteFile(ElfWriter.Write(Traced()));
        try {
            // no debuginfod: the backtrace comes from the image's own .symtab and .eh_frame and libc's .eh_frame
            var (exit, raw, err) = Run(gdb, "-nx", "-batch", "-iex", "set debuginfod enabled off", "-ex", "break compare", "-ex", "run", "-ex", "bt", "-ex", "kill", path);
            var o = Text(raw);
            Assert.Equal(0, exit, $"gdb's exit status ({err.Trim()})");
            Assert.True(o.Contains("Breakpoint 1, ", StringComparison.Ordinal), $"gdb stopped at the breakpoint on compare, set by name:\n{o}\n{err}");
            var bt = o[o.IndexOf("\n#0", StringComparison.Ordinal)..];
            // "#3  0x00007ffff7c42e04 in ?? () from /usr/lib/libc.so.6"; frames of the image have no "from"
            var frames = System.Text.RegularExpressions.Regex.Matches(bt, @"^#\d+\s+(?:0x[0-9a-f]+ in )?(\S+) \([^)]*\)(?: from (\S+))?", System.Text.RegularExpressions.RegexOptions.Multiline)
                .Select(m => (m.Groups[1].Value, m.Groups[2].Success ? m.Groups[2].Value : path)).ToList();
            Assert.True(OursLibcOurs(frames, path), $"gdb's backtrace runs compare, libc's qsort frames, inner, outer, _start, our frames named:\n{bt}");
            Assert.True(frames.Any(f => f.Item1.StartsWith("qsort", StringComparison.Ordinal)), $"gdb names libc's exported qsort_r on the way:\n{bt}");
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    [Law("elf/perf-report")]
    public static void PerfReport() {
        LinuxOnly();
        var perf = Tool("perf");
        var path = WriteFile(ElfWriter.Write(Traced()));
        var data = Path.Combine(Path.GetDirectoryName(path)!, "perf.data");
        try {
            // user-space cycles of our own process (perf_event_paranoid 2 allows it), call chains unwound by DWARF
            // CFI from the samples' stacks, no build-id cache written into the home directory
            var (exit, _, err) = Run(perf, "record", "-q", "-N", "-e", "cpu-clock:u", "-F", "2000", "--call-graph", "dwarf,65528", "--user-callchains", "-o", data, "--", path);
            Assert.Equal(0, exit, $"perf record's exit status ({err.Trim()})");
            var (rexit, raw, rerr) = Run(perf, "report", "-i", data, "--stdio", "--no-children", "-q", "--sort", "dso,sym", "-g", "none");
            Assert.Equal(0, rexit, $"perf report's exit status ({rerr.Trim()})");
            var report = Text(raw);
            // compare holds about a fifth of the samples; inner's own share is a few percent of ~100, so it is checked
            // in the call chains below rather than in the histogram
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(report, $@"%\s+{System.Text.RegularExpressions.Regex.Escape(Path.GetFileName(path))}\s+\[\.\]\s+compare\s*$", System.Text.RegularExpressions.RegexOptions.Multiline), $"perf report attributes samples to compare in the image:\n{report}");
            // each sample's call chain, as perf unwound it from the copied stack with the images' .eh_frame
            var (sexit, sraw, serr) = Run(perf, "script", "-i", data, "-F", "ip,sym,dso");
            Assert.Equal(0, sexit, $"perf script's exit status ({serr.Trim()})");
            var chains = Text(sraw).Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
                .Select(c => System.Text.RegularExpressions.Regex.Matches(c, @"^\s*[0-9a-f]+ (.+?) \((\S+)\)$", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => (m.Groups[1].Value, m.Groups[2].Value)).ToList())
                .Where(c => c.Count > 0).ToList();
            var through = chains.Count(c => OursLibcOurs(c, path));
            var inCompare = chains.Count(c => c[0].Item1 == "compare");
            Assert.True(through > 0, $"some sample in compare unwinds through libc's qsort to inner, outer and _start ({chains.Count} chains, {inCompare} in compare):\n{string.Join("\n\n", chains.Take(3).Select(c => string.Join("\n", c)))}");
            var ourUnknown = chains.SelectMany(c => c).Count(f => f.Item2 == path && f.Item1 == "[unknown]");
            Assert.Equal(0, ourUnknown, "frames in the image that perf could not name");
        } finally {
            Directory.Delete(Path.GetDirectoryName(path)!, true);
        }
    }

    static ExecutableImage BadSymbols(Func<IReadOnlyList<ExecutableSymbol>, IReadOnlyList<ExecutableSymbol>> change) {
        var t = Traced();
        return t with { Symbols = change(t.Symbols!) };
    }

    static ExecutableImage Bad(Func<ExecutableImage, ExecutableImage> change) => change(Hello());

    static readonly (string Name, string Code, Func<ExecutableImage> Image)[] Refusals = [
        ("platform", "EXE01", () => Bad(i => i with { Platform = ExecutablePlatform.Windows })),
        ("empty-text", "EXE02", () => Bad(i => i with { Text = Array.Empty<byte>(), Fixups = [], EntryOffset = 0 })),
        ("entry", "EXE02", () => Bad(i => i with { EntryOffset = (uint)i.Text.Length })),
        ("import-name", "EXE03", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("libc.so.6", "dl sym", "GLIBC_2.34")] })),
        ("library-name", "EXE03", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("", "dlsym", "GLIBC_2.34")] })),
        ("duplicate-import", "EXE04", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("libc.so.6", "write", "GLIBC_2.2.5")] })),
        ("version", "EXE05", () => Bad(i => i with { Imports = [.. i.Imports.Take(3), new("libc.so.6", "dlsym", "")] })),
        ("fixup-range", "EXE06", () => Bad(i => i with { Fixups = [.. i.Fixups, new((uint)i.Text.Length - 2, (uint)i.Text.Length + 2, FixupTarget.Data, 0)] })),
        ("fixup-next", "EXE06", () => Bad(i => i with { Fixups = [i.Fixups[0] with { NextInstruction = i.Fixups[0].At + 9 }, .. i.Fixups.Skip(1)] })),
        ("fixup-overlap", "EXE07", () => Bad(i => i with { Fixups = [.. i.Fixups, i.Fixups[0] with { At = i.Fixups[0].At + 2, NextInstruction = i.Fixups[0].At + 6 }] })),
        ("fixup-target", "EXE08", () => Bad(i => i with { Fixups = [i.Fixups[0] with { TargetOffset = (uint)i.ReadOnly.Length }, .. i.Fixups.Skip(1)] })),
        ("import-slot", "EXE08", () => Bad(i => i with { Fixups = [.. i.Fixups.Select(f => f.Target == FixupTarget.Import ? f with { TargetOffset = 32 } : f)] })),
        ("import-slot-alignment", "EXE08", () => Bad(i => i with { Fixups = [.. i.Fixups.Select(f => f.Target == FixupTarget.Import ? f with { TargetOffset = 4 } : f)] })),
        ("empty-data-target", "EXE08", () => Bad(i => i with { Data = Array.Empty<byte>() })),
        ("symbol-name", "EXE10", () => BadSymbols(s => [.. s.Take(3), s[3] with { Name = "com pare" }])),
        ("symbol-duplicate", "EXE10", () => BadSymbols(s => [.. s.Take(3), s[3] with { Name = "inner" }])),
        ("symbol-range", "EXE11", () => BadSymbols(s => [.. s.Take(3), s[3] with { Size = s[3].Size + 1 }])),
        ("symbol-empty", "EXE11", () => BadSymbols(s => [.. s.Take(3), s[3] with { Size = 0 }])),
        ("symbol-overlap", "EXE12", () => BadSymbols(s => [s[0], s[1] with { Size = s[1].Size + 1 }, .. s.Skip(2)])),
        ("symbol-epilogue", "EXE13", () => BadSymbols(s => [s[0], s[1] with { Epilogues = [s[1].Size] }, .. s.Skip(2)])),
        ("symbol-leaf-epilogue", "EXE13", () => BadSymbols(s => [.. s.Take(3), s[3] with { Epilogues = [0] }])),
        ("symbol-prologue", "EXE13", () => BadSymbols(s => [s[0], s[1] with { Size = 3, Epilogues = [] }, .. s.Skip(2)])),
    ];

    [LawSource]
    public static IEnumerable<Law> Refused() {
        foreach (var (name, code, image) in Refusals) {
            yield return new Law($"elf/refuse-{name}", () => Assert.Refuses(code, () => ElfWriter.Write(image()), $"an image with a bad {name}"));
        }
    }
}
