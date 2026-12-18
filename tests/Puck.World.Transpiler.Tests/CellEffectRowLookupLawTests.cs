using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>A cell effect reads the state rows the document declared before it, and only those, wherever they were
/// written: at the root, in a template body standing for the root, or in a later writing of the section. A compile-time
/// string assigned to a row declared numeric names the row it reads (<c>fromState</c>); assigned to a text row, or to a
/// row not yet declared, it is text. The lookup answers what a scan of the rows in declaration order answers, however
/// many rows the document holds and however often it asks.</summary>
public sealed class CellEffectRowLookupLawTests {
    private const string Source = """
        let label = "seed"
        template rows(prefix) {
          state {
            world {
              for i in range(0, 3) {
                slot $"{prefix}N{i}" = 0
                slot $"{prefix}T{i}": Text = "x"
              }
            }
          }
          rule $"{prefix}Own" {
            when seed == 1
            for i in range(0, 3) {
              $"{prefix}N{i}" = label
              $"{prefix}T{i}" = label
            }
          }
        }
        state {
          world {
            slot seed = 1
            for i in range(0, 3) {
              slot $"rootN{i}" = 0
              slot $"rootT{i}": Text = "x"
            }
          }
        }
        rows("a")
        rule "assign" {
          when seed == 1
          for i in range(0, 3) {
            $"rootN{i}" = label
            $"rootT{i}" = label
            $"aN{i}" = label
            $"aT{i}" = label
            $"lateN{i}" = label
            $"lateT{i}" = label
          }
        }
        state {
          world {
            for i in range(0, 3) {
              slot $"lateN{i}" = 0
              slot $"lateT{i}": Text = "x"
            }
          }
        }
        rule "after" {
          when seed == 1
          lateN0 = label
          lateT0 = label
        }
        """;

    [Fact]
    public void AnEffectReadsTheRowsDeclaredBeforeIt() {
        var compilation = new WorldCompileSession().Compile(cancellationToken: TestContext.Current.CancellationToken, source: Source);

        Assert.True(condition: compilation.Success, userMessage: compilation.Diagnostics.FormatReport(filePath: "lookup.puck"));

        var rules = compilation.RequireJson()["rules"]!.AsArray().ToDictionary(
            elementSelector: static rule => string.Join(separator: ' ', values: rule!["effects"]!.AsArray().Select(selector: static effect =>
                $"{effect!["state"]}:{((effect["fromState"] is null) ? $"text={effect["text"]}" : $"row={effect["fromState"]}")}")),
            keySelector: static rule => rule!["name"]!.GetValue<string>()
        );

        Assert.Equal(expected: 3, actual: rules.Count);
        // Inside the template's body, the rows it declared stand for the root's.
        Assert.Equal(expected: "aN0:row=seed aT0:text=seed aN1:row=seed aT1:text=seed aN2:row=seed aT2:text=seed", actual: rules["aOwn"]);
        // After it, they are the root's; the rows the document declares later are not yet declared.
        Assert.Equal(
            expected: string.Join(separator: ' ', values: Enumerable.Range(count: 3, start: 0).Select(selector: static i =>
                $"rootN{i}:row=seed rootT{i}:text=seed aN{i}:row=seed aT{i}:text=seed lateN{i}:text=seed lateT{i}:text=seed")),
            actual: rules["assign"]
        );
        // Once declared, a later effect reads them.
        Assert.Equal(expected: "lateN0:row=seed lateT0:text=seed", actual: rules["after"]);
    }
}
