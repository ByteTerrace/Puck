using System.Text.Json;
using Puck.Compiler;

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
}
