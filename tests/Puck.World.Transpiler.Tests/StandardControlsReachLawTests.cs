using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>
/// CONTRACT UNDER TEST: a Steam Deck reaches every action the standard world's controls and editor bind, with no keyboard or
/// mouse. Each action either has a pad control on its own page, or a key or mouse input that the Deck's Steam Input layout
/// (<c>src/Puck.Platform.Linux/SteamInput/controller_neptune_puck.vdf</c>) puts on a back button or a trackpad.
/// </summary>
public sealed partial class StandardControlsReachLawTests {
    // Steam's names for keys Puck spells another way; a letter is the same in both.
    private static readonly Dictionary<string, string> SourceByBinding = new(comparer: StringComparer.Ordinal) {
        ["key_press BACK_TICK"] = "keyboard.backtick",
        ["key_press DASH"] = "keyboard.minus",
        ["key_press EQUALS"] = "keyboard.equals",
        ["key_press TAB"] = "keyboard.tab",
        ["mouse_button LEFT"] = "mouse.button1",
        ["mouse_button MIDDLE"] = "mouse.button3",
        ["mouse_wheel SCROLL_DOWN"] = "mouse.wheel",
        ["mouse_wheel SCROLL_UP"] = "mouse.wheel",
    };

    // The right button's drag turns the camera and the body with it, which the right stick does.
    private static readonly HashSet<string> ReachedAnotherWay = ["player.steer"];

    [GeneratedRegex("\"binding\"\\s+\"(?<input>[a-z_]+ [A-Za-z0-9_]+)")]
    private static partial Regex LayoutBinding { get; }

    private static string RepositoryRoot {
        get {
            var directory = AppContext.BaseDirectory;

            while (!File.Exists(path: Path.Combine(path1: directory, path2: "worlds", path3: "standard", path4: "controls.puck"))) {
                directory = Directory.GetParent(path: directory)!.FullName;
            }

            return directory;
        }
    }

    private static HashSet<string> LayoutSources() {
        var layout = File.ReadAllText(path: Path.Combine(RepositoryRoot, "src", "Puck.Platform.Linux", "SteamInput", "controller_neptune_puck.vdf"));
        var sources = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (Match match in LayoutBinding.Matches(input: layout)) {
            var input = match.Groups["input"].Value;

            if (SourceByBinding.TryGetValue(key: input, value: out var source)) {
                _ = sources.Add(item: source);
            } else if (input.StartsWith(comparisonType: StringComparison.Ordinal, value: "key_press ") && (input.Length == 11)) {
                _ = sources.Add(item: $"keyboard.{char.ToLowerInvariant(c: input[10])}");
            } else {
                Assert.StartsWith(actualString: input, expectedStartString: "xinput_button ");
            }
        }

        return sources;
    }
    private static string ActionOf(JsonNode entry) => $"{(entry["channel"] ?? entry["command"])} {entry["scale"]} {entry["text"]}";
    private static string[] SourcesOf(JsonNode entry) => [.. (entry["sources"]?.AsArray() ?? []).Select(selector: static source => source!.GetValue<string>())];

    [InlineData("controls.puck", 40)]
    [InlineData("editor.puck", 25)]
    [Theory]
    public void Every_action_has_a_pad_control_or_a_place_on_the_Decks_layout(string module, int atLeast) {
        var document = WorldCompileSession.Shared.CompileFile(
            cancellationToken: TestContext.Current.CancellationToken,
            path: Path.Combine(RepositoryRoot, "worlds", "standard", module)
        ).RequireJson();
        var layout = LayoutSources();
        var entries = 0;
        var unreached = new List<string>();

        foreach (var overlay in document["bindingOverlays"]!.AsArray()) {
            foreach (var chord in (overlay!["document"]?["chords"]?.AsArray() ?? [])) {
                if (chord!["page"] is not { } page) {
                    continue;
                }

                var rows = (page["entries"]?.AsArray() ?? []);
                var onPad = rows
                    .Where(predicate: static entry => SourcesOf(entry: entry!).Any(predicate: static source => source.StartsWith(comparisonType: StringComparison.Ordinal, value: "gamepad.")))
                    .Select(selector: static entry => ActionOf(entry: entry!))
                    .ToHashSet();

                foreach (var entry in rows) {
                    ++entries;

                    if (
                        !onPad.Contains(item: ActionOf(entry: entry!)) &&
                        !SourcesOf(entry: entry!).Any(predicate: layout.Contains) &&
                        !ReachedAnotherWay.Contains(item: $"{entry!["command"]}")
                    ) {
                        unreached.Add(item: $"{page["id"]}: {ActionOf(entry: entry!)} [{string.Join(separator: ", ", value: SourcesOf(entry: entry!))}]");
                    }
                }
            }
        }

        Assert.True(condition: (entries >= atLeast), userMessage: $"{module} has only {entries} bindings to check");
        Assert.Empty(collection: unreached);
    }
}
