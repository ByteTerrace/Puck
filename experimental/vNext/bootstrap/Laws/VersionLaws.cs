using Puck.Compiler.X64;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>x86/versions: versions of a function that came out with the same code have one place in the image, and nothing else has.</summary>
public static class VersionLaws {
    public static void Joined() {
        static string Mixed(string name, string by) => $$"""
            fn @{{name}}(%x: u64) -> (u64) effect sim {
              %k = const u64 {{by}}
              %y = xor %x, %k
              %m = mul.wrap %y, %k
              return %m
            }
            """;
        static string Twice(string name, string of) => $$"""
            fn @{{name}}(%x: u64) -> (u64) effect sim {
              %a = call @{{of}}(%x) -> (u64)
              %b = call @{{of}}(%a) -> (u64)
              return %b
            }
            """;
        string[] callers = ["mixed'1", "mixed'2", "mixed'3", "other", "twice'1", "twice'2", "twice'3"];
        var pir = $$"""
            module V

            {{Mixed("mixed'1", "97")}}
            {{Mixed("mixed'2", "97")}}
            {{Mixed("mixed'3", "101")}}
            {{Mixed("other", "97")}}
            {{Twice("twice'1", "mixed'1")}}
            {{Twice("twice'2", "mixed'2")}}
            {{Twice("twice'3", "mixed'3")}}

            fn @all(%x: u64) -> (u64) effect sim {
              {{string.Join("\n  ", callers.Select((c, i) => $"%v{i + 1} = call @{c}({(i == 0 ? "%x" : $"%v{i}")}) -> (u64)"))}}
              return %v{{callers.Length}}
            }
            """;
        using var native = Native.Load(pir, ["all"]);
        int At(string name) => native.Code.Function(name).Offset;
        // The two callers call versions that are the same, so they are the same too.
        Assert.True(At("mixed'1") == At("mixed'2") && At("twice'1") == At("twice'2"), "two versions with the same code have two places");
        Assert.True(At("mixed'3") != At("mixed'1") && At("twice'3") != At("twice'1"), "versions with different numbers have one place");
        Assert.True(At("other") != At("mixed'1"), "two functions of different names have one place, and a trace would tell of the wrong one");
        Assert.True(native.Code.Standing.Count() == native.Code.Functions.Count - 2, "another function than the two versions has no place of its own");
        static ulong Mix(ulong x, ulong k) => unchecked((x ^ k) * k);
        foreach (var x in (ulong[])[0, 1, 97, ulong.MaxValue, 0x9E3779B97F4A7C15]) {
            var want = x;
            foreach (var k in (ulong[])[97, 97, 101, 97, 97, 97, 97, 97, 101, 101]) want = Mix(want, k);
            var got = (ulong)native.Call("all", (long)x);
            Assert.True(got == want, $"the versions give {got} of {x}, and it is {want}");
        }
        Console.WriteLine($"x86/versions: {native.Code.Functions.Count} functions have {native.Code.Standing.Count()} places");
    }
}
