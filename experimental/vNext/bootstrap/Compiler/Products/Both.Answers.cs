using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

static partial class Both {
    const string ListName = "sources.txt";

    // Files with the same module name in two cases are different programs. A standard module, including
    // its tests, can be shared. Paths in the list are relative to the checkout or to the comparison folder.
    static string FileOf(string home, Source s) => s.File is null ? s.Path : Path.GetRelativePath(home, s.File).Replace('\\', '/');
    static string ProgramOf(string home, Source[] sources) => Bodies.Hash(string.Join('\n', sources.Select(s => FileOf(home, s)).Order(StringComparer.Ordinal))).ToString();

    /// <summary>The bodies before the first pass. Checking the tests can add versions that no ordinary call needs.</summary>
    /// <param name="Names">What the names in the code and the tests stand for.</param>
    internal sealed record Original(Module Main, Module? Tests, HashSet<Reference> Names) {
        public Module All => Tests ?? Main;

        public Dictionary<string, string> Functions(bool beside) {
            IEnumerable<Function> chosen = beside ? (Tests?.Functions ?? []).Where(f => !IsTest(f.Name))
                : Main.Functions.Concat((Tests?.Functions ?? []).Where(f => IsTest(f.Name)));
            return chosen.ToDictionary(f => f.Name, f => {
                var text = Printer.Print(new Module(Main.Name, [], new[] { f }));
                return text[text.IndexOf("fn @", StringComparison.Ordinal)..].TrimEnd('\n', '}');
            }, StringComparer.Ordinal);
        }
    }

    internal sealed record Fault(Source Source, Span Span, string Code, string Problem, bool InModule);
    internal sealed record Answer(Compiled Product, IReadOnlyDictionary<string, Lazy<Original>> Originals, Fault[] Errors, string Report) {
        public bool Succeeded => Product.Succeeded && Errors.Length == 0;
        public IReadOnlyDictionary<string, ModuleProduct> Modules => Product.Modules;
        public IReadOnlyDictionary<string, DeclaredInterface> Interfaces => Product.Interfaces;
        public Original Of(string name) => Originals[name].Value;
    }

    internal static Answers From(Shelf shelf) => new Current(shelf);
    internal static Answers From(string home, string? folder, Shelf shelf) => folder is null ? From(shelf) : new Saved(home, folder);

    /// <summary>The only questions about the reference checker. Each standalone file has its own module namespace.</summary>
    internal abstract class Answers {
        public virtual string? Folder => null;
        public virtual void BeforeGrowth(IReadOnlyList<string> asked) { }
        public virtual void Share(Source[][] programs) { }
        public abstract Answer Check(Source[] sources, Source? alone = null);
    }
}
