using System.Reflection;
using System.Runtime.CompilerServices;

namespace Puck.Compiler;

/// <summary>
/// The compiler's own methods, made into machine code on other threads while the first sources are read. A command that compiles one small world runs some
/// 6,000 of them once, and waiting for each in turn was three quarters of its time.
/// </summary>
static class Ahead {
    /// <summary>More threads than this gain nothing.</summary>
    const int Most = 3;

    public static void Start() {
        var threads = Math.Min(Most, Environment.ProcessorCount - 1);
        if (threads > 0) Run(() => {
            const BindingFlags Own = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
            // A delegate has methods that no platform runs.
            var types = new[] { typeof(Ahead), typeof(Pir.Module), typeof(SpirV.Backend) }.SelectMany(t => t.Assembly.GetTypes())
                .Where(t => !t.ContainsGenericParameters && !t.IsAssignableTo(typeof(Delegate)));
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
