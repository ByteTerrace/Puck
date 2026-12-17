using System.Xml.Linq;
using Puck.Cli.Analysis;
using Xunit;

namespace Puck.Cli.Source.Tests;

// Reduced xUnit TRX shape from a Puck suite. Synthetic outcomes exercise inconsistent and incomplete hosts.
public sealed class MutationRunLawTests {
    private static MutationRun Run(int exit = 0, string outcome = "Passed", int failed = 0, string name = "a") =>
        MutationRun.Read(exit: exit, milliseconds: 10, report: XDocument.Parse(text: $$"""
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="b" outcome="Passed" />
                <UnitTestResult testName="{{name}}" outcome="{{outcome}}" />
                <UnitTestResult testName="explicit" outcome="NotRunnable" />
              </Results>
              <ResultSummary><Counters total="3" executed="2" failed="{{failed}}" /></ResultSummary>
            </TestRun>
            """));

    [Fact]
    public void AFailedHostMustNameItsFailuresAndRunTheSameCasesAsTheControl() {
        var control = Run();
        var mutant = Run(exit: CliTestRun.TestsFailed, outcome: "Failed", failed: 1);

        mutant.RequireSameTests(control: control);
        Assert.Equal(expected: ["a"], actual: mutant.Failed);
        Assert.Throws<InvalidDataException>(testCode: () => Run(name: "c").RequireSameTests(control: control));
        Assert.Throws<InvalidDataException>(testCode: () => Run(exit: CliTestRun.TestsFailed));
        Assert.Throws<InvalidDataException>(testCode: () => Run(outcome: "Failed", failed: 1));
        Assert.Throws<InvalidDataException>(testCode: () => Run(exit: CliTestRun.TestsFailed, outcome: "Failed"));
        Assert.Throws<InvalidDataException>(testCode: () => Run(outcome: "NotExecuted"));
    }
}
