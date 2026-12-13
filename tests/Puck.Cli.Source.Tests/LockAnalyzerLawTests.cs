using System.Text.Json;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

public sealed class LockAnalyzerLawTests {
    [Fact]
    public void ALockHeldAcrossABlockingCallAndALockInsideAnotherAreReportedButAMonitorWaitIsNot() {
        using var scratch = new TemporaryDirectory(prefix: "puck-locks-");

        File.WriteAllText(Path.Combine(path1: scratch.RootPath, path2: "Gates.cs"), """
            class C {
                readonly object m_gate = new();
                readonly object m_inner = new();
                void Holds(Task task, ManualResetEventSlim signal, IForkPool pool) {
                    lock (m_gate) {
                        task.Wait();
                        signal.Wait();
                        pool.Fork(1, null);
                        PoolFork.Run(2, static _ => { });
                        HostWaits.Acquire();
                        var text = string.Join(",", "a", "b");
                        Monitor.Wait(m_gate);
                        HostWaits.OnCondition(m_gate);
                        Action later = () => task.Wait();
                        lock (m_inner) { }
                    }
                }
            }
            """);

        var (exit, output, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["scan", scratch.RootPath, "--only", "locks"]));
        Assert.True(condition: (exit == 0), userMessage: error);
        var records = output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n').Select(selector: line => JsonDocument.Parse(line)).ToArray();

        try {
            string[] TextsOf(string kind) => records
                .Where(predicate: record => (record.RootElement.GetProperty(propertyName: "kind").GetString() == kind))
                .Select(selector: record => record.RootElement.GetProperty(propertyName: "text").GetString()!)
                .ToArray();

            string[] heldWaits = ["m_gate held across task.Wait", "m_gate held across signal.Wait", "m_gate held across pool.Fork", "m_gate held across PoolFork.Run", "m_gate held across HostWaits.Acquire"];
            string[] nested = ["m_gate -> m_inner"];

            Assert.Equal(expected: heldWaits, actual: TextsOf(kind: "held-wait"));
            Assert.Equal(expected: nested, actual: TextsOf(kind: "nested"));
            Assert.Equal(expected: 2, actual: TextsOf(kind: "lock").Length);
        } finally {
            foreach (var record in records) { record.Dispose(); }
        }
    }
}
