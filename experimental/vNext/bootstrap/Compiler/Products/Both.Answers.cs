using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

static partial class Both {
    const string ListName = "sources.txt";

    // Files with the same module name in two cases are different programs. A standard module, including
    // its tests, can be shared. Paths in the list are relative to the checkout or to the comparison folder.
    static string FileOf(string home, Source s) => s.File is null ? s.Path : Path.GetRelativePath(home, s.File).Replace('\\', '/');
    static string ProgramOf(string home, Source[] sources) => Bodies.Hash(string.Join('\n', sources.Select(s => FileOf(home, s)).Order(StringComparer.Ordinal))).ToString();

    /// <summary>Where the scripts of a module wait, and which scripts each function starts.</summary>
    internal sealed record Scripts(Front.ScriptWait[] Waits, (string From, string[] To)[] Starts) {
        public string Text => string.Concat(Waits.Select(w => $"wait\t{w.Name}\t{w.NodeAt}\t{string.Join(',', w.Waits)}\n").Concat(Starts.Select(s => $"start\t{s.From}\t{string.Join(',', s.To)}\n")));

        public static Scripts Of(string text) {
            static string[] All(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries);
            var rows = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).ToLookup(r => r[0], StringComparer.Ordinal);
            return new([.. rows["wait"].Select(r => new Front.ScriptWait(r[1], int.Parse(r[2]), [.. All(r[3]).Select(int.Parse)]))], [.. rows["start"].Select(r => (r[1], All(r[2])))]);
        }
    }

    /// <summary>The bodies before the first pass. Checking the tests can add versions that no ordinary call needs.</summary>
    /// <param name="Explained">What `why` plays, or null where the checker in C# makes none that is valid, as for a module that no world can have. It is large, so nobody keeps it.</param>
    /// <param name="Names">What the names in the code and the tests stand for.</param>
    internal sealed record Original(Module Main, Module? Tests, HashSet<Reference> Names, Scripts Scripts, Func<Module?> Explained) {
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

    /// <summary>A module specialized with the numbers that a world instance gives it.</summary>
    internal sealed record Version(string World, string Instance, ModuleProduct Product, Seq<Seq<UInt128>> Numbers, Lazy<Original> Original) {
        public string GivenKey => string.Join(' ', Numbers.Select(n => string.Join(',', n)));
    }

    internal sealed record Fault(Source Source, Span Span, string Code, string Problem, bool InModule);
    internal sealed record Answer(Compiled Product, IReadOnlyDictionary<string, Lazy<Original>> Originals, Fault[] Errors, string Report, Version[] Versions) {
        /// <summary>The states of the modules of the program that ran before this one, for a <c>migrate</c> (<see cref="Cases.Before"/>).</summary>
        public IReadOnlyDictionary<string, LayoutDescriptor> Earlier { get; init; } = new Dictionary<string, LayoutDescriptor>();
        public LayoutDescriptor? Before(string name) => Earlier.GetValueOrDefault(name);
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

        protected static IReadOnlyDictionary<string, LayoutDescriptor> States(IReadOnlyDictionary<string, ModuleProduct>? before) =>
            before?.ToDictionary(m => m.Key, m => m.Value.State, StringComparer.Ordinal) ?? [];
    }
}
