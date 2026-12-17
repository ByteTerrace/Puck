using System.Reflection;
using System.Runtime.Loader;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Puck.Cli.Analysis;
using Xunit;

namespace Puck.Cli.Source.Tests;

// The schema is only a faster way to run single edits, so every edit it holds must behave exactly as that edit made
// alone in the source, and the reach it records must name the test that reached each edit and no other.
public sealed class MutationSchemaLawTests {
    // A synthetic subject: one of each mutation site the sampler knows, small enough to run every edit on every input.
    private const string Subject = """
        public static class Subject {
            private static int s_calls;

            public static int Calls => s_calls;

            public static int Classify(int x, bool flag) {
                if (x < 0) { return -1; }
                var total = 0;

                for (var i = 0; i <= x; i++) { total += i; }
                if (flag && (x == 3)) { Count(); }
                if (x is > 10 and var big) { return big + total; }
                return total + (flag ? 1 : 0);
            }
            public static bool TryHalf(int x, out int half) {
                if ((x % 2) != 0) {
                    half = 0;

                    return false;
                }
                half = (x / 2);

                return true;
            }
            public static System.Collections.Generic.IEnumerable<int> Upto(int n) {
                var i = 0;

                while (i < n) { yield return i++; }
            }
            public static string Name(object value) {
                if (value is not string text) { return "?"; }
                return text.Length > 1 || text == "a" ? text : "short";
            }
            private static void Count() { s_calls++; }
        }
        """;

    private static readonly int[] Inputs = [-2, 0, 1, 2, 3, 7, 11, 12];

    [Fact]
    public void EveryEditInTheSchemaBehavesAsTheSameEditMadeAloneAndNoActiveEditAsTheOriginal() {
        var original = Compile(source: Subject);
        var mutations = Mutation.Enumerate(compilation: original, root: Path.GetTempPath(), trees: original.SyntaxTrees);
        var schema = MutationSchema.Build(cancellationToken: TestContext.Current.CancellationToken, mutations: mutations, original: original);
        var image = Emit(compilation: schema.Compilation);

        Assert.True(mutations.Length >= 20, $"only {mutations.Length} edits");
        Assert.Equal(expected: Observe(image: Emit(compilation: original), active: null), actual: Observe(image: image, active: -1) );
        foreach (var mutation in schema.Compiled) {
            var alone = mutation.Apply(original: original);

            Assert.Equal(expected: $"{mutation.Site} {mutation.Change}{Environment.NewLine}{Observe(image: Emit(compilation: alone), active: null)}", actual: $"{mutation.Site} {mutation.Change}{Environment.NewLine}{Observe(image: image, active: mutation.Id)}");
        }
        // Left out as invalid only when the same edit alone does not compile; this subject holds no edit the schema cannot.
        foreach (var id in schema.Invalid.Keys) {
            var mutation = mutations.Single(predicate: candidate => (candidate.Id == id));

            Assert.False(Emits(compilation: mutation.Apply(original: original)), $"{mutation.Site} {mutation.Change} compiles alone: {schema.Invalid[id]}");
        }
        Assert.Empty(schema.Unrepresented);
        Assert.Contains(collection: schema.Compiled, filter: static mutation => (mutation.Form == MutationForm.Swap));
    }
    [Fact]
    public void ReachNamesTheTestThatReachedEachEditAndMarksTheRestUnattributed() {
        var original = Compile(source: Subject);
        var mutations = Mutation.Enumerate(compilation: original, root: Path.GetTempPath(), trees: original.SyntaxTrees);
        var schema = MutationSchema.Build(cancellationToken: TestContext.Current.CancellationToken, mutations: mutations, original: original);
        var hits = Directory.CreateTempSubdirectory(prefix: "puck-reach-");

        try {
            var loaded = RunInAndOutsideThisTest(hits: hits.FullName, image: Emit(compilation: schema.Compilation));

            // The recorder holds its file open until the load that owns it is collected.
            for (var attempt = 0; (attempt < 20) && loaded.IsAlive; attempt++) {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            var reach = MutationReach.Read(directory: hits.FullName);
            var here = $"{typeof(MutationSchemaLawTests).FullName}.{nameof(ReachNamesTheTestThatReachedEachEditAndMarksTheRestUnattributed)}";
            var first = schema.Compiled.Single(predicate: mutation => (mutation.Change == "negate if") && (mutation.Line == 7));
            var loop = schema.Compiled.Single(predicate: mutation => mutation.Change == "<= -> <");
            var other = schema.Compiled.Where(predicate: static mutation => mutation.Line is > 25 and < 34).ToArray();

            Assert.Equal(expected: [here, MutationSchema.Unattributed], actual: reach.Methods(id: first.Id).Order(comparer: StringComparer.Ordinal).Reverse());
            Assert.False(reach.Covers(id: loop.Id, method: here));
            Assert.True(reach.Unattributed(id: loop.Id));
            Assert.All(collection: other, action: mutation => Assert.False(reach.Reaches(id: mutation.Id)));
        } finally {
            hits.Delete(recursive: true);
        }
    }
    [Fact]
    public void ATornLastRecordIsIgnoredAndEachMethodCountsOncePerEdit() {
        var reach = MutationReach.Parse(lines: ["3\tA.B", "3\tA.B", "3\t*", "4\tA.C", "x\tA.D", "5\t", "6"]);

        Assert.Equal(expected: ["*", "A.B"], actual: reach.Methods(id: 3).Order(comparer: StringComparer.Ordinal));
        Assert.True(reach.Unattributed(id: 3));
        Assert.False(reach.Unattributed(id: 4));
        Assert.False(reach.Reaches(id: 5));
        Assert.False(reach.Reaches(id: 6));
    }

    // A negative input returns at the first branch, so this test reaches neither the loop nor anything after it; a thread
    // that carries no test context then runs the loop. Returns the unloaded load, to be collected.
    [System.Runtime.CompilerServices.MethodImpl(methodImplOptions: System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RunInAndOutsideThisTest(byte[] image, string hits) {
        var context = new AssemblyLoadContext(isCollectible: true, name: "reach");
        var assembly = context.LoadFromStream(assembly: new MemoryStream(buffer: image));
        var classify = assembly.GetType(name: "Subject", throwOnError: true)!.GetMethod(name: "Classify")!;

        assembly.GetType(name: "Puck.MutationSchema.Mutants", throwOnError: true)!.GetField(name: "Hits", bindingAttr: (BindingFlags.NonPublic | BindingFlags.Static))!.SetValue(obj: null, value: hits);
        _ = classify.Invoke(obj: null, parameters: [-2, false]);
        var outside = new Thread(start: () => classify.Invoke(obj: null, parameters: [3, true]));

        using (ExecutionContext.SuppressFlow()) { outside.Start(); }
        outside.Join();
        context.Unload();

        return new WeakReference(target: context);
    }
    private static Compilation Compile(string source) => CSharpCompilation.Create(
        assemblyName: "Subject",
        options: new CSharpCompilationOptions(outputKind: OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
        references: ((string)AppContext.GetData(name: "TRUSTED_PLATFORM_ASSEMBLIES")!).Split(separator: Path.PathSeparator)
            .Where(predicate: static path => Path.GetFileName(path: path) is "System.Runtime.dll" or "System.Private.CoreLib.dll" or "System.Collections.Concurrent.dll" or "System.Collections.dll" or "System.Linq.dll" or "System.Threading.dll" or "System.Runtime.Extensions.dll")
            .Select(selector: static path => MetadataReference.CreateFromFile(path: path)),
        syntaxTrees: [CSharpSyntaxTree.ParseText(path: "Subject.cs", text: Subject)]
    );
    private static byte[] Emit(Compilation compilation) {
        using var image = new MemoryStream();
        var result = compilation.Emit(peStream: image);

        Assert.True(result.Success, string.Join(separator: Environment.NewLine, values: result.Diagnostics));
        return image.ToArray();
    }
    private static bool Emits(Compilation compilation) {
        using var image = new MemoryStream();

        return compilation.Emit(peStream: image).Success;
    }
    // Runs every entry point on every input in a fresh load, and spells each answer or exception type on its own line.
    private static string Observe(byte[] image, int? active) {
        var context = new AssemblyLoadContext(isCollectible: true, name: "observe");

        try {
            var assembly = context.LoadFromStream(assembly: new MemoryStream(buffer: image));
            var subject = assembly.GetType(name: "Subject", throwOnError: true)!;

            if (active is { } id) {
                var switches = assembly.GetType(name: "Puck.MutationSchema.Mutants", throwOnError: true)!;

                // A reach run of this very suite must not record the subject's edits as its own.
                switches.GetField(name: "Hits", bindingAttr: (BindingFlags.NonPublic | BindingFlags.Static))!.SetValue(obj: null, value: null);
                switches.GetField(name: "Active", bindingAttr: (BindingFlags.NonPublic | BindingFlags.Static))!.SetValue(obj: null, value: id);
            }
            string Call(string name, params object?[] arguments) {
                try {
                    var result = subject.GetMethod(name: name)!.Invoke(obj: null, parameters: arguments);

                    return (result is IEnumerable<int> sequence) ? string.Join(separator: ",", values: sequence.Take(count: 50)) : $"{result}|{string.Join(separator: ",", values: arguments)}";
                } catch (TargetInvocationException exception) {
                    return exception.InnerException!.GetType().Name;
                }
            }

            return string.Join(separator: Environment.NewLine, values: Inputs.SelectMany(selector: x => new[] {
                Call(name: "Classify", x, false), Call(name: "Classify", x, true), Call(name: "TryHalf", x, null),
                Call(name: "Upto", x), Call(name: "Name", x), Call(name: "Name", new string(c: 'a', count: Math.Clamp(value: x, min: 0, max: 3))),
            }).Append(element: $"calls {subject.GetProperty(name: "Calls")!.GetValue(obj: null)}"));
        } finally {
            context.Unload();
        }
    }
}
