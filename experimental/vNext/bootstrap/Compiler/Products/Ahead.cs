using System.Reflection;
using System.Runtime.CompilerServices;

namespace Puck.Compiler;

/// <summary>Pre-JITs compiler methods on background threads while initial sources are read.</summary>
/// <remarks>In a small-world compile, roughly 6,000 methods ran once and synchronous JIT took about three quarters of the time. The three-worker cap reflects observed diminishing returns.</remarks>
static class Ahead {
    const int Most = 3;

    /// <summary>Type-name prefixes ordered roughly by when compilation reaches them.</summary>
    static readonly string[] First = ["Puck.Compiler.Parser", "Puck.Compiler.Lexer", "Puck.Compiler.Syntax", "Puck.Compiler.Session", "Puck.Compiler.Shelf", "Puck.Compiler.Records", "Puck.Compiler.ModuleInterface", "Puck.Compiler.Doors", "Puck.Compiler.Builder", "Puck.Formats", "Puck.Compiler.Words",
        "Puck.Compiler.Checker", "Puck.Compiler.Formula", "Puck.Compiler.Lowering", "Puck.Compiler.Bodies", "Puck.Pir", "Puck.Compiler.X64"];

    public static void Start() {
        var threads = Math.Min(Most, Environment.ProcessorCount - 1);
        if (threads > 0) Run(() => {
            const BindingFlags Own = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            // Skip delegates because their methods are runtime-generated and cannot be prepared on all platforms.
            var types = new[] { typeof(Formats.Digest), typeof(Ahead), typeof(Pir.Module), typeof(SpirV.Backend) }.SelectMany(t => t.Assembly.GetTypes())
                .Where(t => !t.ContainsGenericParameters && !t.IsAssignableTo(typeof(Delegate)))
                .OrderBy(t => Array.FindIndex(First, f => t.FullName!.StartsWith(f, StringComparison.Ordinal)) is >= 0 and var at ? at : First.Length);
            MethodBase[] methods = [.. types.SelectMany(t => t.GetMethods(Own).Concat<MethodBase>(t.GetConstructors(Own))).Where(m => !m.IsAbstract && !m.ContainsGenericParameters)];
            var next = -1;
            void Work() {
                while (Interlocked.Increment(ref next) is var i && i < methods.Length) RuntimeHelpers.PrepareMethod(methods[i].MethodHandle);
            }
            for (var t = 1; t < threads; t++) Run(Work);
            Work();
        });
    }

    static void Run(ThreadStart work) => new Thread(work) { IsBackground = true }.Start();
}
