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
    /// <summary><c>Front.Job</c>, with the members of its <c>Executables.Image</c> and its <c>Resources.Identity</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Job {
        public Tree.Arena Arena;
        public Tree.View Code, Constants;
        public int Data, Entry;
        public Tree.View Functions, Names, Unwind, Returns, Imports, Texts, Fixups;
        public Tree.View Product, Company, Description, File, Version, VersionText, Made;
        public int Subsystem, Signed;
    }

    /// <summary>The file of the program <paramref name="code"/> for <paramref name="platform"/>. Windows alone knows a program with a <paramref name="window"/> of its own and an <paramref name="identity"/>.</summary>
    public static byte[] Executable(MachineCode code, ExecutablePlatform platform, bool window = false, ProgramIdentity? identity = null) {
        var (names, texts, unwind, returns) = (new StringBuilder("\0"), new List<byte>(), new List<byte>(), new List<int>());
        PlacedFunction[] standing = [.. code.Standing];
        var functions = new int[7 * standing.Length];
        for (var i = 0; i < standing.Length; i++) {
            var f = standing[i];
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
        Job to = default;
        fixed (void* a = code.Text, b = code.Tables, c = functions, d = allNames, e = allUnwind, f = allReturns, g = imports, h = allTexts, i = fixups) {
            (to.Code, to.Constants, to.Names, to.Unwind, to.Texts) = (new(a, code.Text.Length), new(b, code.Tables.Length), new(d, allNames.Length), new(e, allUnwind.Length), new(h, allTexts.Length));
            (to.Functions, to.Returns, to.Imports, to.Fixups) = (new(c, standing.Length), new(f, allReturns.Length), new(g, code.Imports.Count), new(i, code.Fixups.Count));
            (to.Data, to.Entry) = (64 * code.Cells.Count, code.Function(Thunks.ProcessStart).Offset);
            to.Subsystem = platform == ExecutablePlatform.Linux ? 0 : window ? 2 : 3;
            return Done(Entered("make_program"), &to, identity) ?? throw new InvalidOperationException("the system gave no memory for the file of a program");
        }
    }

    /// <summary>
    /// <paramref name="file"/>, a program for Windows that <see cref="Executable"/> made with an identity, once more without a signature, and with another version if
    /// <paramref name="version"/> is given. Null for any other file. <paramref name="signed"/> says whether the file has a signature, and not whether that is worth anything.
    /// </summary>
    public static byte[]? Stamped(byte[] file, out bool signed, string? version = null, string? text = null) {
        Job to = default;
        fixed (void* a = file) {
            to.Code = new(a, file.Length);
            var stamped = Done(Entered("stamp_program"), &to, version is null ? null : new("", "", version, "", "", text));
            signed = to.Signed != 0;
            return stamped;
        }
    }

    /// <summary>The SPIR-V module of the stage <paramref name="entry"/> of <paramref name="module"/>, which <c>src/compiler/shaders.puck</c> writes. What shaders cannot do is refused (<c>PIR11</c>).</summary>
    public static byte[] Shader(Module module, string entry) {
        Verifier.Verify(module);
        Job to = default;
        var (text, name) = (Encoding.UTF8.GetBytes(Printer.Print(module) + (Entered("make_shader") == 0 ? null : lacking ?? throw Older("shader_math.puck"))), Encoding.UTF8.GetBytes(entry));
        fixed (void* a = text, b = name) {
            (to.Code, to.Names) = (new(a, text.Length), new(b, name.Length));
            return Done(Entered("make_shader"), &to, null) ?? throw new InvalidOperationException("the system gave no memory for a shader");
        }
    }

    /// <summary>Hands a job over and takes its file, or null without one. What the job says instead of a file is thrown.</summary>
    static byte[]? Done(nint entry, Job* job, ProgramIdentity? who) {
        if (entry == 0) throw Older("executables.puck or shaders.puck");
        byte[] texts = [.. new[] { who?.Product, who?.Company, who?.Description, who?.FileName, who?.Version, who?.VersionText ?? who?.Version }.SelectMany(x => Encoding.UTF8.GetBytes(x ?? ""))];
        fixed (byte* at = texts) {
            var next = at;
            Tree.View In(string? text) {
                var bytes = Encoding.UTF8.GetByteCount(text ?? "");
                next += bytes;
                return new(next - bytes, bytes);
            }
            (job->Product, job->Company, job->Description, job->File) = (In(who?.Product), In(who?.Company), In(who?.Description), In(who?.FileName));
            (job->Version, job->VersionText) = (In(who?.Version), In(who?.VersionText ?? who?.Version));
            var answer = ((delegate* unmanaged<Job*, nint, long>)entry)(job, made.Value.System);
            try {
                var said = job->Made.Of<byte>();
                if (answer == 0) return said.ToArray();
                if (said.IsEmpty) return null;
                var words = Encoding.UTF8.GetString(said);
                var code = words.IndexOf(' ');
                throw new Refusal(words[..code], words[(code + 1)..]);
            } finally {
                Close((nint)job);
            }
        }
    }
}
