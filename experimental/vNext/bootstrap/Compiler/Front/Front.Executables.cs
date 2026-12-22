using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>The system that is to start a program.</summary>
public enum ExecutablePlatform { Windows, Linux }

/// <summary>Who a program for Windows says it is, in its manifest and its version (<c>spec/executables.md</c> §3). <paramref name="Version"/> is four numbers in <c>0..=65535</c>.</summary>
public sealed record ProgramIdentity(string Product, string Company, string Version, string Description, string FileName, string? VersionText = null);

/// <summary>The files of programs, which <c>src/compiler/elf.puck</c> and <c>pe.puck</c> write. Here is only how a program gets there and a file comes back.</summary>
public static unsafe partial class Front {
    /// <summary>The bytes that <c>front.puck</c> wants for a <c>Job</c>. It keeps its arena behind what is named here.</summary>
    const int JobBytes = 512;

    /// <summary>The first members of <c>Job</c> in <c>src/compiler/front.puck</c>, which says what each is.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Job {
        public nint Code, Constants, Functions, Names, Unwind, Returns, Imports, Texts, Fixups, Identity;
        public fixed ulong Memory[4];
        public int CodeLength, ConstantsLength, FunctionCount, NamesLength, UnwindLength, ReturnCount, ImportCount, TextsLength, FixupCount, Data, Entry;
        public fixed int Lengths[6];
        public int Subsystem, System, Signed;
        public nint Made;
        public ulong MadeLength;
    }

    /// <summary>The file of the program <paramref name="code"/> for <paramref name="platform"/>. Windows alone knows a program with a <paramref name="window"/> of its own and an <paramref name="identity"/>.</summary>
    public static byte[] Executable(MachineCode code, ExecutablePlatform platform, bool window = false, ProgramIdentity? identity = null) {
        var (names, texts, unwind, returns) = (new StringBuilder("\0"), new List<byte>(), new List<byte>(), new List<int>());
        var functions = new int[7 * code.Functions.Count];
        for (var i = 0; i < code.Functions.Count; i++) {
            var f = code.Functions[i];
            int[] row = [f.Offset, f.Size, names.Length, unwind.Count, f.Unwind?.Length ?? 0, returns.Count, f.Unwind is null ? 0 : f.Epilogues.Count];
            row.CopyTo(functions, 7 * i);
            names.Append(f.Name).Append('\0');
            if (f.Unwind is null) continue;
            unwind.AddRange(f.Unwind);
            returns.AddRange(f.Epilogues);
        }
        names.Replace(' ', ':');
        var imports = new int[6 * code.Imports.Count];
        var slots = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < code.Imports.Count; i++) {
            slots.Add(code.Imports[i].Name, i);
            var at = 6 * i;
            foreach (var text in (string?[])[code.Imports[i].Library, code.Imports[i].Symbol, code.Imports[i].Version]) {
                var bytes = Encoding.UTF8.GetBytes(text ?? "");
                (imports[at++], imports[at++]) = (texts.Count, bytes.Length);
                texts.AddRange(bytes);
            }
        }
        var cells = code.Cells.Select((name, i) => (name, i)).ToDictionary(c => c.name, c => 64 * c.i, StringComparer.Ordinal);
        var fixups = new int[4 * code.Fixups.Count];
        for (var i = 0; i < code.Fixups.Count; i++) {
            var x = code.Fixups[i];
            var (target, offset) = x.Target.Kind switch {
                SymbolKind.Table => (1, code.TableOffsets[x.Target.Name] + x.Past),
                SymbolKind.Cell => (2, cells[x.Target.Name] + x.Past),
                SymbolKind.Import => (3, slots[x.Target.Name]),
                SymbolKind.Function => throw new InvalidOperationException("a call is placed when the module links"),
            };
            int[] row = [x.At, x.Next, target, offset];
            row.CopyTo(fixups, 4 * i);
        }
        var (allNames, allTexts, allUnwind, allReturns) = (Encoding.ASCII.GetBytes(names.ToString()), texts.ToArray(), unwind.ToArray(), returns.ToArray());
        var job = stackalloc byte[JobBytes];
        ref var to = ref *(Job*)job;
        fixed (void* a = code.Text, b = code.Tables, c = functions, d = allNames, e = allUnwind, f = allReturns, g = imports, h = allTexts, i = fixups) {
            (to.Code, to.Constants, to.Functions, to.Names, to.Unwind, to.Returns, to.Imports, to.Texts, to.Fixups) = ((nint)a, (nint)b, (nint)c, (nint)d, (nint)e, (nint)f, (nint)g, (nint)h, (nint)i);
            (to.CodeLength, to.ConstantsLength, to.FunctionCount, to.NamesLength, to.UnwindLength) = (code.Text.Length, code.Tables.Length, code.Functions.Count, allNames.Length, allUnwind.Length);
            (to.ReturnCount, to.ImportCount, to.TextsLength, to.FixupCount) = (allReturns.Length, code.Imports.Count, allTexts.Length, code.Fixups.Count);
            (to.Data, to.Entry) = (64 * code.Cells.Count, code.Function(Thunks.ProcessStart).Offset);
            to.Subsystem = platform == ExecutablePlatform.Linux ? 0 : window ? 2 : 3;
            return Done(made.Value.Make, (Job*)job, identity) ?? throw new InvalidOperationException("the system gave no memory for the file of a program");
        }
    }

    /// <summary>
    /// <paramref name="file"/>, a program for Windows that <see cref="Executable"/> made with an identity, once more without a signature, and with another version if
    /// <paramref name="version"/> is given. Null for any other file. <paramref name="signed"/> says whether the file has a signature, and not whether that is worth anything.
    /// </summary>
    public static byte[]? Stamped(byte[] file, out bool signed, string? version = null, string? text = null) {
        var job = stackalloc byte[JobBytes];
        ref var to = ref *(Job*)job;
        fixed (void* a = file) {
            (to.Code, to.CodeLength) = ((nint)a, file.Length);
            var stamped = Done(made.Value.Stamp, (Job*)job, version is null ? null : new("", "", version, "", "", text));
            signed = to.Signed != 0;
            return stamped;
        }
    }

    /// <summary>The SPIR-V module of the stage <paramref name="entry"/> of <paramref name="module"/>, which <c>src/compiler/shaders.puck</c> writes. What shaders cannot do is refused (<c>PIR11</c>).</summary>
    public static byte[] Shader(Module module, string entry) {
        Verifier.Verify(module);
        var job = stackalloc byte[JobBytes];
        ref var to = ref *(Job*)job;
        var (text, name) = (Encoding.UTF8.GetBytes(Printer.Print(module)), Encoding.UTF8.GetBytes(entry));
        fixed (void* a = text, b = name) {
            (to.Code, to.Names, to.CodeLength, to.NamesLength) = ((nint)a, (nint)b, text.Length, name.Length);
            return Done(made.Value.Shade, (Job*)job, null) ?? throw new InvalidOperationException("the system gave no memory for a shader");
        }
    }

    /// <summary>Hands a job over and takes its file, or null without one. What the job says instead of a file is thrown.</summary>
    static byte[]? Done(nint entry, Job* job, ProgramIdentity? who) {
        if (entry == 0) {
            throw new InvalidOperationException("this puckc was built with a seed from before src/compiler/executables.puck or shaders.puck: run `puckc seed` and build again");
        }
        string[] texts = who is null ? [] : [who.Product, who.Company, who.Description, who.FileName, who.Version, who.VersionText ?? who.Version];
        for (var i = 0; i < texts.Length; i++) job->Lengths[i] = 2 * texts[i].Length;
        for (var i = 0; i < pages.Value.Length; i++) job->Memory[i] = (ulong)pages.Value[i];
        job->System = OperatingSystem.IsWindows() ? 1 : 2;
        fixed (char* identity = string.Concat(texts)) {
            job->Identity = (nint)identity;
            var answer = ((delegate* unmanaged<nint, long>)entry)((nint)job);
            try {
                var said = new ReadOnlySpan<byte>((void*)job->Made, checked((int)job->MadeLength));
                if (answer == 0) return said.ToArray();
                if (said.IsEmpty) return null;
                var words = Encoding.UTF8.GetString(said);
                var code = words.IndexOf(' ');
                throw new Refusal(words[..code], words[(code + 1)..]);
            } finally {
                _ = ((delegate* unmanaged<nint, long>)made.Value.Close)((nint)job);
            }
        }
    }
}
