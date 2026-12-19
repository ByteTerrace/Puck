using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;

namespace Puck.Laws;

internal static class Clang {
    internal static string Directory => Path.Combine(Paths.Root, "bootstrap", "Laws", "M9");
    internal static byte[] Object(string name) => File.ReadAllBytes(Path.Combine(Directory, name + ".elf"));

    const string Flags = "--target=x86_64-unknown-linux-gnu -std=c17 -O2 -march=x86-64-v3 -ffreestanding -fPIC -fvisibility=hidden -fno-strict-aliasing -mno-red-zone -fno-omit-frame-pointer -fno-ident -Wall -Wextra -Werror";

    internal static string Run(string compiler, params string[] args) {
        using var process = Process.Start(new ProcessStartInfo(compiler, args) {
            WorkingDirectory = Directory, UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true,
        })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode, $"{compiler} {string.Join(' ', args)}");
        return output;
    }

    internal static string Compiler() {
        var paths = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).ToList();
        if (OperatingSystem.IsWindows()) {
            paths.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LLVM", "bin"));
        } else {
            paths.Add("/usr/lib/llvm-19/bin");
        }
        foreach (var dir in paths.Where(Path.IsPathFullyQualified).Distinct()) {
            foreach (var name in new[] { "clang", "clang-19", "clang-19.1.6" }) {
                var file = Path.Combine(dir, OperatingSystem.IsWindows() ? name + ".exe" : name);
                if (File.Exists(file) && Run(file, "--version").Split('\n')[0].Split(' ').Contains("19.1.6")) {
                    return file;
                }
            }
        }
        throw new LawFailure("not run: clang 19.1.6 unavailable");
    }

    [Law("measure/clang-bytes", Slow = true)]
    public static void Rebuild() {
        var compiler = Compiler();
        var dir = Scratch.Fresh("clang");
        foreach (var name in new[] { "clang", "scalar" }) {
            var output = Path.Combine(dir, name + ".elf");
            string[] extra = name == "scalar" ? ["-fno-vectorize", "-fno-slp-vectorize"] : [];
            Run(compiler, [.. Flags.Split(' '), .. extra, "-c", "kernels.c", "-o", output]);
            Assert.Bytes(Object(name), File.ReadAllBytes(output), $"{name} from {compiler}");
        }
    }
}

public sealed unsafe partial class Native {
    // Only the two trusted ET_REL fixtures. ELF gABI §4 and AMD64 psABI §4.4:
    // one text, constants and S + A - P references. No dynamic loader, external symbols or writable data.
    internal static Native FromClang(string name) {
        var obj = Clang.Object(name);
        int U16(int p) => BitConverter.ToUInt16(obj, p);
        int I32(int p) => BitConverter.ToInt32(obj, p);
        int I64(int p) => checked((int)BitConverter.ToInt64(obj, p));
        string Str(int p) => Encoding.ASCII.GetString(obj, p, Array.IndexOf(obj, (byte)0, p) - p);
        Assert.True(obj.AsSpan(0, 6).SequenceEqual("\u007fELF\u0002\u0001"u8) && U16(16) == 1 && U16(18) == 62 && U16(58) == 64, name);
        int Header(int i) => I64(40) + 64 * i;
        int Offset(int i) => I64(Header(i) + 24);
        int Size(int i) => I64(Header(i) + 32);
        var sections = Enumerable.Range(0, U16(60)).ToDictionary(i => Str(Offset(U16(62)) + I32(Header(i))));
        var code = sections[".text"];
        var text = obj.AsSpan(Offset(code), Size(code)).ToArray().ToList();
        var data = new List<byte>();
        var starts = new Dictionary<int, int>();
        foreach (var (section, id) in sections.Where(s => s.Key.StartsWith(".rodata", StringComparison.Ordinal))) {
            var align = I64(Header(id) + 48);
            while (data.Count % align != 0) { data.Add(0); }
            starts.Add(id, data.Count);
            data.AddRange(obj.AsSpan(Offset(id), Size(id)));
        }

        var symbols = sections[".symtab"];
        int SymbolAt(int i) => Offset(symbols) + 24 * i;
        var functions = new List<PlacedFunction>();
        var takes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < Size(symbols) / 24; i++) {
            var s = SymbolAt(i);
            if (U16(s + 6) != code || (obj[s + 4] & 15) != 2) { continue; }
            var function = Str(Offset(I32(Header(symbols) + 40)) + I32(s));
            var start = I64(s + 8);
            functions.Add(new(function, start, I64(s + 16), null, 0, []));
            if ((obj[s + 4] >> 4) != 1) { continue; }
            // The only C signatures here have full-width integer/pointer arguments. Reuse exactly
            // the same Windows or System V to Puck adapter as Native.Load on the other side.
            var count = function switch {
                "update" => 1, "by_word" or "by_instruction" or "hash" or "fmul" or "xxh3" => 3, "verify" => 4, _ => 2,
            };
            takes.Add(function, count);
            var thunk = Thunks.MakeInbound(function, Platform, Enumerable.Repeat(AbiType.U64, count).ToArray(),
                function is "parse" or "verify" ? AbiType.U64 : null);
            var call = thunk.Fixups.Single();
            BinaryPrimitives.WriteInt32LittleEndian(thunk.Code.AsSpan(call.At), start - text.Count - call.Next);
            functions.Add(new(Thunks.Inbound(function).Name, text.Count, thunk.Code.Length, thunk.Unwind, 0, thunk.Epilogues));
            text.AddRange(thunk.Code);
        }

        var bytes = text.ToArray();
        var fixups = new List<Fixup>();
        var offsets = new Dictionary<string, int>();
        var relocations = sections[".rela.text"];
        for (var i = 0; i < Size(relocations); i += 24) {
            var r = Offset(relocations) + i;
            var at = I64(r);
            var s = SymbolAt(I32(r + 12));
            var target = I64(s + 8) + I64(r + 16);
            var section = U16(s + 6);
            Assert.True(I32(r + 8) is 2 or 4, "only PC32 and local PLT32 references");
            if (section == code) {
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(at), target - at);
            } else {
                var key = $"ref{i}";
                offsets.Add(key, starts[section] + target + 4);
                fixups.Add(new(at, at + 4, new Symbol(SymbolKind.Table, key)));
            }
        }
        return new Native(takes, new MachineCode(bytes, [.. data], functions, fixups, offsets, [], []), new Dictionary<string, nint>());
    }
}
