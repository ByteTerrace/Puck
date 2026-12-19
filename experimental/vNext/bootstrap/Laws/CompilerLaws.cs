using System.Diagnostics;
using System.Text.Json;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>What the compiler is, so that machines which build it alike know that they have the same one (spec/plan.md §1, compiler_id).</summary>
public static class CompilerLaws {
    /// <summary>
    /// One SDK compiles the compiler everywhere. Another patch of it may give the same source other code, and so another compiler_id:
    /// global.json names one version and rolls forward to none, here and at the repository root, whichever directory a build starts in.
    /// </summary>
    [Law("compiler/one-sdk")]
    public static void OneSdk() {
        static (string Version, string Roll) Sdk(string path) {
            using var json = JsonDocument.Parse(File.ReadAllText(path));
            var sdk = json.RootElement.GetProperty("sdk");
            return (sdk.GetProperty("version").GetString()!, sdk.TryGetProperty("rollForward", out var roll) ? roll.GetString()! : "(unset, which rolls to a later patch)");
        }
        var ours = Sdk(Path.Combine(Paths.Root, "global.json"));
        Assert.Equal("disable", ours.Roll, "vNext's global.json rollForward");
        var repository = Path.Combine(Paths.Root, "..", "..", "global.json");  // an exported vNext stands alone
        if (File.Exists(repository)) {
            Assert.Equal(ours, Sdk(repository), "the repository root's global.json against vNext's");
        }
    }

    /// <summary>A compiler with a library missing has no identity: it says which one, and does not name itself as some other compiler.</summary>
    [Law("compiler/whole")]
    public static void Whole() {
        string[] libraries = ["Puck.Executables", "Puck.Formats", "Puck.Pir", "Puck.SpirV", "puckc"];
        var directory = Scratch.Fresh("compiler-whole");
        string At(string library) => Path.Combine(directory, library + ".dll");
        foreach (var l in libraries) {
            File.Copy(Path.Combine(AppContext.BaseDirectory, l + ".dll"), At(l));
        }
        Assert.Equal(CompilerIdentity.Own, CompilerIdentity.Of(directory, "puckc"), "these are the compiler, whole");
        foreach (var l in libraries) {
            File.Move(At(l), At(l) + ".away");
            try {
                var id = CompilerIdentity.Of(directory, "puckc");
                throw new LawFailure($"without {l}.dll the compiler names itself {id}");
            } catch (FileNotFoundException e) {
                Assert.True(e.Message.Contains(l + ".dll", StringComparison.Ordinal), $"the refusal names {l}.dll: {e.Message}");
            }
            File.Move(At(l) + ".away", At(l));
        }
    }

    /// <summary>
    /// The compiler's identity is its code's. A copy of its sources built in another directory is the same compiler; so it is with a
    /// comment added, and with a file's line endings changed, though both give libraries of other bytes, by the PDB's checksum, as
    /// another OS does. With one constant changed, or one byte of a table, it is another.
    /// </summary>
    [Law("compiler/identity-is-code", Slow = true, Within = 120)]   // a clean build and three source edits
    public static void IdentityIsCode() {
        Console.WriteLine($"compiler: {CompilerIdentity.Own}");
        var copy = Scratch.Fresh("compiler");
        foreach (var f in new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Build.rsp", ".editorconfig", "global.json", "nuget.config" }) {
            File.Copy(Path.Combine(Paths.Root, f), Path.Combine(copy, f));
        }
        foreach (var project in new[] { "Compiler", "Crypto", "Executables", "Formats", "Pir", "SpirV" }) {
            var from = Path.Combine(Paths.Root, "bootstrap", project);
            foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(from, f)).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".csproj", StringComparison.Ordinal))) {
                if (f.Split(Path.DirectorySeparatorChar)[0] is not ("bin" or "obj")) {
                    var to = Path.Combine(copy, "bootstrap", project, f);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(Path.Combine(from, f), to);
                }
            }
        }
        var output = Path.Combine(copy, "bootstrap", "Compiler", "bin", "Release", "net11.0");
        Digest Built(bool restore = false) {
            var start = new ProcessStartInfo("dotnet", ["build", Path.Combine(copy, "bootstrap", "Compiler", "Compiler.csproj"), "-c", "Release", "--disable-build-servers", "-v", "quiet", "-nologo"]) {
                WorkingDirectory = copy, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            };
            if (!restore) start.ArgumentList.Add("--no-restore");
            using var p = Process.Start(start)!;
            var said = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            Assert.True(p.ExitCode == 0, $"the copy builds:\n{said}");
            return CompilerIdentity.Of(output, "puckc");
        }
        byte[] Library(string name) => File.ReadAllBytes(Path.Combine(output, name + ".dll"));
        Digest With(string file, string from, string to) {
            var path = Path.Combine(copy, "bootstrap", file);
            var text = File.ReadAllText(path);
            Assert.True(text.Split(from).Length == 2, $"{file} has '{from}' once");
            File.WriteAllText(path, text.Replace(from, to, StringComparison.Ordinal));
            var id = Built();
            File.WriteAllText(path, text);
            return id;
        }
        Assert.Equal(CompilerIdentity.Own, Built(restore: true), "the same sources built in another directory");
        var (formats, puckc) = (Library("Puck.Formats"), Library("puckc"));
        var words = Path.Combine(copy, "bootstrap", "Formats", "Sha256Words.cs");
        File.WriteAllText(words, File.ReadAllText(words).ReplaceLineEndings("\r\n"));
        Assert.Equal(CompilerIdentity.Own, With("Compiler/Products/Session.cs", "public const int MostBuilt = 64;", "// A comment, and the lines after it move.\n    public const int MostBuilt = 64;"), "a comment added to puckc, and Formats' line endings changed");
        Assert.True(!formats.AsSpan().SequenceEqual(Library("Puck.Formats")) && !puckc.AsSpan().SequenceEqual(Library("puckc")), "both edits reached the libraries' bytes");
        var constant = With("Compiler/Products/Session.cs", "MostBuilt = 64;", "MostBuilt = 65;");
        Assert.True(constant != CompilerIdentity.Own, "one constant of puckc changed");
        var table = With("Formats/Pkm.cs", "0x4B, 0x4D, 0x01]", "0x4B, 0x4D, 0x02]");
        Assert.True(table != CompilerIdentity.Own && table != constant, "one byte of a table of Formats changed");
    }
}
