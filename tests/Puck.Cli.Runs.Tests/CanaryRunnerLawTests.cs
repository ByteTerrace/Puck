using Puck.Cli.Canary;
using Puck.Testing;

using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// Proves, without a World, how the canary runner reads a leg's transcript: an environment that could not run it is named
/// only from the World's own announcement, and every armed pipeline wait must resolve without running out its deadline.
/// </summary>
public sealed class CanaryRunnerLawTests : IDisposable {
    private readonly TemporaryDirectory m_directory = new(bestEffortDelete: true, prefix: "puck-cli-tests-canary-runner-");

    private static CanaryTranscript Transcript(string runDirectory, string[]? stdout = null, string[]? stderr = null) => new(
        RunDirectory: runDirectory,
        Stderr: (stderr ?? []),
        Stdout: (stdout ?? [])
    );

    public void Dispose() => m_directory.Dispose();
    [Fact]
    public void TheRunnerNamesAnUnsupportedEnvironmentOnlyFromItsAnnouncement() {
        const string Host = "[world.host: unsupported: vulkan device unavailable: no adapter]";

        Assert.Equal(
            expected: Host,
            actual: CanaryRun.UnsupportedReason(
                exitCode: 2,
                transcript: Transcript(
                    runDirectory: m_directory.RootPath,
                    stderr: [Host]
                )
            )
        );
        // The exit code alone, or the line under another exit code, is not the announcement.
        Assert.Null(@object: CanaryRun.UnsupportedReason(
            exitCode: 2,
            transcript: Transcript(runDirectory: m_directory.RootPath)
        ));
        Assert.Null(@object: CanaryRun.UnsupportedReason(
            exitCode: 1,
            transcript: Transcript(
                runDirectory: m_directory.RootPath,
                stderr: [Host]
            )
        ));
        Assert.NotNull(@object: CanaryRun.UnsupportedReason(
            exitCode: 0,
            transcript: Transcript(
                runDirectory: m_directory.RootPath,
                stderr: ["[pipeline: ink unsupported: The shader tool 'dxc' was not found.]"]
            )
        ));
        Assert.NotNull(@object: CanaryRun.UnsupportedReason(
            exitCode: 0,
            transcript: Transcript(
                runDirectory: m_directory.RootPath,
                stderr: ["[pipeline: ink wait compiled unsupported: The shader tool 'dxc' was not found.]"]
            )
        ));
        Assert.Null(@object: CanaryRun.UnsupportedReason(
            exitCode: 0,
            transcript: Transcript(
                runDirectory: m_directory.RootPath,
                stderr: ["[pipeline: ink wait compiled failed: failed pass 'visualize']"]
            )
        ));
        Assert.Null(@object: CanaryRun.UnsupportedReason(
            exitCode: 2,
            transcript: Transcript(
                runDirectory: m_directory.RootPath,
                stderr: ["[world.host: unsupported: http listener 127.0.0.1:8080 unavailable: already in use]"]
            )
        ));
    }
    [Fact]
    public void EveryArmedPipelineWaitMustResolveWithoutRunningOutItsDeadline() {
        var reached = CanaryRun.PipelineWaitInvariants(transcript: Transcript(
            runDirectory: m_directory.RootPath,
            stderr: ["[pipeline: feedback wait installed reached]", "[pipeline: feedback wait submitted 2 failed: candidate refused]", "[pipeline: feedback wait counted 1 reached]", "[pipeline: feedback wait resized 32 32 reached]"],
            stdout: ["[pipeline.wait: feedback installed armed for at most 10s]", "[pipeline.wait: feedback submitted 2 armed for at most 10s]", "[pipeline.wait: feedback counted 1 armed for at most 10s]", "[pipeline.wait: feedback resized 32 32 armed for at most 10s]"]
        ));

        Assert.Equal(
            expected: 5,
            actual: reached.Count
        );

        Assert.All(
            collection: reached,
            action: static result => Assert.True(
                condition: result.Passed,
                userMessage: result.Detail
            )
        );
        var timedOut = CanaryRun.PipelineWaitInvariants(transcript: Transcript(
            runDirectory: m_directory.RootPath,
            stderr: ["[pipeline: feedback wait submitted 2 timed out after 10s: frames=1 ready=true]"],
            stdout: ["[pipeline.wait: feedback submitted 2 armed for at most 10s]"]
        ));

        Assert.Contains(
            collection: timedOut,
            filter: static result => (!result.Passed && result.Detail.Contains(
                comparisonType: StringComparison.Ordinal,
                value: "submitted 2: timed out"
            ))
        );
        var resizeTimedOut = CanaryRun.PipelineWaitInvariants(transcript: Transcript(
            runDirectory: m_directory.RootPath,
            stderr: ["[pipeline: feedback wait resized 32 32 timed out after 10s: requested=64x64 extent=64x64]"],
            stdout: ["[pipeline.wait: feedback resized 32 32 armed for at most 10s]"]
        ));

        Assert.Contains(
            collection: resizeTimedOut,
            filter: static result => (!result.Passed && result.Detail.Contains(
                comparisonType: StringComparison.Ordinal,
                value: "resized 32 32: timed out"
            ))
        );
        var unresolved = CanaryRun.PipelineWaitInvariants(transcript: Transcript(
            runDirectory: m_directory.RootPath,
            stdout: ["[pipeline.wait: feedback captured armed for at most 10s]"]
        ));

        Assert.Contains(
            collection: unresolved,
            filter: static result => !result.Passed
        );
        Assert.Empty(collection: CanaryRun.PipelineWaitInvariants(transcript: Transcript(runDirectory: m_directory.RootPath)));
    }
}
