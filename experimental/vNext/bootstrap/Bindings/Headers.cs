using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Bindings;

/// <summary>
/// Asks clang what C headers say. Each name that is wanted becomes a constant of a C++ source, and clang's LLVM IR says what it is worth. Nothing that
/// clang makes is run, so the headers may be those of another system.
/// </summary>
/// <param name="clang">The path of clang.</param>
/// <param name="options">The target and the directories of the headers.</param>
/// <param name="before">What stands before the questions: the <c>#include</c> lines.</param>
public sealed partial class Headers(string clang, IReadOnlyList<string> options, string before, string source) {
    // A type is one number: its shape, its bytes and its sign. A function is 1 if it takes more than it names, its result and its parameters.
    const string Asks = """
        namespace puck {
        template<class T> constexpr long long code() {
            if constexpr (__is_void(T)) return 0;
            else if constexpr (__is_enum(T)) return code<__underlying_type(T)>();
            else if constexpr (__is_pointer(T)) return 3080;
            else if constexpr (__is_integral(T)) return 1000 + (long long)sizeof(T) * 10 + (T(-1) < T(0));
            else if constexpr (__is_floating_point(T)) return 2001 + (long long)sizeof(T) * 10;
            else return 4000 + (long long)sizeof(T) * 10;
        }
        template<int N> struct Row { long long all[N]; };
        template<class F> struct Said;
        template<class R, class... A, bool N> struct Said<R (*)(A...) noexcept(N)> { static constexpr Row<sizeof...(A) + 2> row = {{0, code<R>(), code<A>()...}}; };
        template<class R, class... A, bool N> struct Said<R (__attribute__((noreturn)) *)(A...) noexcept(N)> : Said<R (*)(A...)> {};
        template<class R, class... A, bool N> struct Said<R (*)(A..., ...) noexcept(N)> { static constexpr Row<sizeof...(A) + 2> row = {{1, code<R>(), code<A>()...}}; };
        }

        """;

    [GeneratedRegex(@"^ask\.cpp:(\d+):\d+: error: ", RegexOptions.Multiline)] private static partial Regex Refused();
    [GeneratedRegex(@"^@puck_(\d+) = .*? constant (.*)$", RegexOptions.Multiline)] private static partial Regex Answered();
    [GeneratedRegex(@"i64 (-?\d+)")] private static partial Regex Whole();
    [GeneratedRegex(@"\[(\d+) x i64\] zeroinitializer")] private static partial Regex Zeros();

    public Model Read(Wanted wanted) {
        var model = new Model(source);
        var questions = new List<(string Code, Action<BigInteger[]> Take)>();
        static string Row(string values, int count) => $"constexpr puck::Row<{count}> puck_@ = {{{{{values}}}}};";
        foreach (var name in wanted.Functions) {
            void Take(BigInteger[] said) => model.Functions[name] = new(name, null, [.. said.Skip(2).Select((k, i) => new Parameter($"{i}", Decode(k)))], Decode(said[1]), said[0] == 1);
            // One of the two is refused: a name is that of a function or that of a type.
            questions.Add(($"constexpr auto puck_@ = puck::Said<__typeof__(&{name})>::row;", Take));
            questions.Add(($"constexpr auto puck_@ = puck::Said<{name}>::row;", Take));
        }
        foreach (var name in wanted.Constants) {
            questions.Add((Row($"(long long)({name})", 1), said => model.Constants[name] = said[0]));
        }
        foreach (var (name, paths) in wanted.Structs) {
            var members = new Dictionary<string, Member>(StringComparer.Ordinal);
            questions.Add((Row($"(long long)sizeof({name})", 1), said => model.Structs[name] = new(name, (int)said[0], members)));
            foreach (var path in paths) {
                questions.Add((Row($"(long long)__builtin_offsetof({name}, {path}), (long long)sizeof((({name}*)0)->{path})", 2), said => members[path] = new((int)said[0], (int)said[1])));
                // An array at the end that says no length has a place and no size.
                questions.Add((Row($"(long long)__builtin_offsetof({name}, {path})", 1), said => members.TryAdd(path, new((int)said[0], 0))));
            }
        }
        var head = before + Asks;
        var first = head.Count(c => c == '\n') + 1;
        var kept = Enumerable.Range(0, questions.Count).ToHashSet();
        // The first run finds what the headers do not have, and the second one leaves it out.
        for (var run = 0; run < 2; run++) {
            var code = new StringBuilder(head);
            for (var i = 0; i < questions.Count; i++) {
                // `extern` with a value draws a warning, which is off, and gives the constant a name that the IR keeps.
                code.Append(kept.Contains(i) ? $"extern \"C\" {{ extern {questions[i].Code.Replace("@", $"{i}")} }}" : "").Append('\n');
            }
            var (said, errors) = Run(code.ToString());
            var refused = Refused().Matches(errors).Select(m => int.Parse(m.Groups[1].Value) - first).ToHashSet();
            if (refused.Count == 0 && said.Length > 0) {
                foreach (Match m in Answered().Matches(said)) {
                    var row = Zeros().Match(m.Groups[2].Value) is { Success: true } zeros ? new BigInteger[int.Parse(zeros.Groups[1].Value)]
                        : m.Groups[2].Value.Contains("zeroinitializer") ? new BigInteger[2]
                        : [.. Whole().Matches(m.Groups[2].Value).Select(n => BigInteger.Parse(n.Groups[1].Value, CultureInfo.InvariantCulture))];
                    questions[int.Parse(m.Groups[1].Value)].Take(row);
                }
                return model;
            }
            if (refused.Count == 0 || refused.Any(i => i < 0 || i >= questions.Count)) {
                throw new BindingFailure($"clang refuses the headers themselves:\n{string.Join('\n', errors.Split('\n').Where(l => l.Contains("error")).Take(8))}");
            }
            kept.ExceptWith(refused);
        }
        throw new BindingFailure("clang still refuses a question after those that it had refused were left out");
    }

    static Kind Decode(BigInteger code) {
        var (shape, bytes, signed) = ((int)code / 1000, (int)code % 1000 / 10, (int)code % 10 == 1);
        return shape switch {
            0 => Kind.None,
            1 => new(Shape.Integer, bytes, signed, ""),
            2 => new(Shape.Real, bytes, true, ""),
            3 => Kind.Pointer(""),
            _ => new(Shape.Record, bytes, false, ""),
        };
    }

    (string Said, string Errors) Run(string code) {
        var start = new ProcessStartInfo(clang) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false) };
        foreach (var option in (string[])["-x", "c++", "-std=c++17", "-w", "-ferror-limit=0", "-fno-caret-diagnostics", "-S", "-emit-llvm", .. options, "-o", "-", "-"]) {
            start.ArgumentList.Add(option);
        }
        using var process = Process.Start(start) ?? throw new BindingFailure($"`{clang}` does not start");
        var (said, errors) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        process.StandardInput.Write("#line 1 \"ask.cpp\"\n" + code);
        process.StandardInput.Close();
        process.WaitForExit();
        return (said.Result, errors.Result);
    }
}
