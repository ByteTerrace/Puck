using System.Text.Json;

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
}
