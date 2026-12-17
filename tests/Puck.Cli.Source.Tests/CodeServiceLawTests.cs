using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;

using Microsoft.Win32.SafeHandles;

using Puck.Cli.Analysis;
using Puck.Testing;

using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// THE LAW: the service is never needed and never in the way. It gives the answer the asking process would have given; one
/// that is absent, dead, silent or of another build costs a question nothing but time; it holds no file or directory of
/// its checkout, ends when the checkout goes or another takes its place, and yields to a machine short of memory. A client
/// with fewer rights than the service gets an answer only where that takes no build.
/// </summary>
public sealed partial class CodeServiceLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<Task<int>> StartAsync(CodeScratchSolution scratch, CancellationToken stop) {
        var running = new CodeService(clock: TimeProvider.System, target: scratch.Target).RunAsync(cancellationToken: stop);
        var client = new CodeServiceClient(target: scratch.Target);

        while (await client.StatusAsync(cancellationToken: Token, stop: false) is null) {
            if (running.IsCompleted) { Assert.Fail(message: $"the service ended with {await running} while it was being waited for"); }
        }
        return running;
    }
    private static string Spell(CodeAnswer answer) => $"{answer.ExitCode} {answer.Coverage?.State}\n{string.Join(separator: '\n', values: answer.Output)}\n{string.Join(separator: '\n', values: answer.Messages)}";

    [Fact]
    public async Task AServedAnswerIsTheOneTheAskerWouldGive() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var running = await StartAsync(scratch: scratch, stop: stop.Token);
        var client = new CodeServiceClient(target: scratch.Target);

        foreach (var query in new[] { scratch.References(name: "Counter"), scratch.References(name: "Conter"), scratch.Anatomy(every: true, "Use"), scratch.Declarations() }) {
            var served = await client.AskAsync(cancellationToken: Token, query: query);
            var own = await CodeQueries.AskAsync(cancellationToken: Token, inProcess: true, query: query);

            Assert.Null(@object: served.Trouble);
            Assert.Equal(actual: Spell(answer: served.Answer!), expected: Spell(answer: own));
            Assert.Equal(actual: served.Answer!.Document, expected: own.Document);
            // A question asked again, and several at once, read the same.
            foreach (var again in await Task.WhenAll(tasks: Enumerable.Range(count: 4, start: 0).Select(selector: _ => client.AskAsync(cancellationToken: Token, query: query)))) { Assert.Equal(actual: Spell(answer: again.Answer!), expected: Spell(answer: own)); }
        }
        // A second service finds the first and leaves it be.
        Assert.Equal(actual: await new CodeService(clock: TimeProvider.System, target: scratch.Target).RunAsync(cancellationToken: Token), expected: 0);
        Assert.NotNull(@object: await client.StatusAsync(cancellationToken: Token, stop: true));
        Assert.Equal(actual: await running, expected: 0);
        Assert.Null(@object: CodeServiceRecord.Read(store: CodeWorkspace.StoreOf(root: scratch.Root)));
        Assert.Null(@object: await client.StatusAsync(cancellationToken: Token, stop: false));
    }
    [Fact]
    public async Task LookingAtAServiceDoesNotKeepItBusy() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var running = await StartAsync(scratch: scratch, stop: stop.Token);
        var client = new CodeServiceClient(target: scratch.Target);

        _ = await client.AskAsync(cancellationToken: Token, query: scratch.References(name: "Counter"));
        // Asked for its status without a pause, it grows idle all the same, gives back what the question took, and says so.
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        while ((await client.StatusAsync(cancellationToken: Token, stop: false) is { } status) && !((status.IdleSeconds >= 3) && (status.HeldMb > 0) && !status.CompilingAhead)) {
            Assert.True(condition: (System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: started) < TestLiveness.Bound), userMessage: status.ToString());
        }
        await stop.CancelAsync();
        Assert.Equal(actual: await running, expected: 0);
    }
    [Fact]
    public async Task AServiceHoldsNothingOfItsCheckoutAndEndsWhenTheCheckoutGoes() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        var running = await StartAsync(scratch: scratch, stop: Token);
        var client = new CodeServiceClient(target: scratch.Target);

        Assert.Equal(actual: (await client.AskAsync(cancellationToken: Token, query: scratch.References(name: "Made"))).Answer!.ExitCode, expected: 0);
        Assert.NotEmpty(collection: Directory.EnumerateFiles(path: CodeWorkspace.StoreOf(root: scratch.Root), searchOption: SearchOption.AllDirectories, searchPattern: "names"));
        // The generator compiled from the checkout is loaded, the facts are kept, and the pipe is open: the tree still goes.
        foreach (var file in Directory.EnumerateFiles(path: scratch.Root, searchOption: SearchOption.AllDirectories, searchPattern: "*")) { File.SetAttributes(fileAttributes: FileAttributes.Normal, path: file); }
        Directory.Delete(path: scratch.Root, recursive: true);
        Assert.False(condition: Directory.Exists(path: scratch.Root));
        Assert.Equal(actual: await running.WaitAsync(cancellationToken: Token, timeout: TestLiveness.Bound), expected: 0);
        Assert.False(condition: Directory.Exists(path: scratch.Root), userMessage: "the service wrote into a checkout that was gone");
        _ = Directory.CreateDirectory(path: scratch.Root);
    }
    [Fact]
    public async Task AServiceThatAnotherReplacedEnds() {
        using var scratch = await CodeScratchSolution.CreateAsync();
        var running = await StartAsync(scratch: scratch, stop: Token);

        new CodeServiceRecord(Pipe: "another", ProcessId: 1, StartTicks: 1).Write(store: CodeWorkspace.StoreOf(root: scratch.Root));
        Assert.Equal(actual: await running.WaitAsync(cancellationToken: Token, timeout: TestLiveness.Bound), expected: 0);
        // The record is the other's, and stays.
        Assert.Equal(actual: CodeServiceRecord.Read(store: CodeWorkspace.StoreOf(root: scratch.Root))!.Pipe, expected: "another");
        Assert.NotEqual(actual: CodeServiceWire.PipeOf(build: "one", target: scratch.Target), expected: CodeServiceWire.PipeOf(build: "two", target: scratch.Target));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task AServiceThatDiesOrFallsSilentLeavesTheAskerToAnswer(bool dies) {
        using var scratch = await CodeScratchSolution.CreateAsync();
        var target = scratch.Target;
        // Something holds the service's pipe, takes the question, and then ends or says nothing.
        await using var pipe = PipeTrust.Listen(first: true, name: CodeServiceWire.PipeOf(build: CodeServiceWire.Build, target: target));
        var taking = Task.Run(cancellationToken: Token, function: async () => {
            await pipe.WaitForConnectionAsync(cancellationToken: Token);
            _ = await CodeServiceWire.ReceiveAsync<CodeServiceRequest>(cancellationToken: Token, stream: pipe);
            await CodeServiceWire.SendAsync(cancellationToken: Token, message: new CodeServiceReply { Working = true }, stream: pipe);
            if (dies) { pipe.Disconnect(); }
        });
        var outcome = await new CodeServiceClient(silence: TimeSpan.FromSeconds(seconds: 1), target: target).AskAsync(cancellationToken: Token, query: scratch.References(name: "Counter"));

        await taking;
        Assert.Null(@object: outcome.Answer);
        Assert.Contains(actualString: outcome.Trouble, expectedSubstring: (dies ? "ended before it answered" : "stopped answering"));
        Assert.Equal(actual: (await CodeQueries.AskAsync(cancellationToken: Token, inProcess: true, query: scratch.References(name: "Counter"))).ExitCode, expected: 0);
    }
    [Fact]
    public async Task AClientWithFewerRightsIsAnsweredButNeverBuiltFor() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Elsewhere only the service's own user can reach its pipe."); }
        using var scratch = await CodeScratchSolution.CreateAsync();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token: Token);
        var running = await StartAsync(scratch: scratch, stop: stop.Token);

        // Being able to list pipe names does not prove access to a checkout's service record.
        await using (var unknown = (OperatingSystem.IsWindows() ? ConnectConfined(name: CodeServiceWire.PipeOf(build: CodeServiceWire.Build, target: scratch.Target)) : throw new PlatformNotSupportedException())) {
            await CodeServiceWire.SendAsync(cancellationToken: Token, message: new CodeServiceRequest { Reader = "wrong", Status = true }, stream: unknown);
            _ = await Assert.ThrowsAnyAsync<IOException>(testCode: () => CodeServiceWire.ReceiveAsync<CodeServiceReply>(cancellationToken: Token, stream: unknown));
        }
        // Nothing was read yet, and reading runs what the project files say: not on behalf of the confined client.
        var early = await AskConfinedAsync(scratch: scratch, query: scratch.References(name: "Counter"));

        Assert.Null(@object: early.Answer);
        Assert.Contains(actualString: early.NeedsBuild, expectedSubstring: "have not been read yet");
        var own = (await new CodeServiceClient(target: scratch.Target).AskAsync(cancellationToken: Token, query: scratch.References(name: "Counter"))).Answer!;

        Assert.Equal(actual: own.ExitCode, expected: 0);
        Assert.Equal(actual: Spell(answer: (await AskConfinedAsync(scratch: scratch, query: scratch.References(name: "Counter"))).Answer!), expected: Spell(answer: own));
        // Confined clients may also ask declarations for files inside the checkout, never outside it.
        var declOwn = (await new CodeServiceClient(target: scratch.Target).AskAsync(cancellationToken: Token, query: scratch.Declarations())).Answer!;
        var declConfined = await AskConfinedAsync(scratch: scratch, query: scratch.Declarations());

        Assert.Equal(actual: Spell(answer: declConfined.Answer!), expected: Spell(answer: declOwn));
        using var outside = new TemporaryDirectory();
        var outsideFile = outside.WriteText(name: "Outside.cs", text: "public class Outside { }\n");
        var outsideQuery = scratch.Declarations() with { Declarations = scratch.Declarations().Declarations! with { Files = [outsideFile] } };
        var outsideReply = await ConfinedAsync(scratch: scratch, request: new CodeServiceRequest { Ask = outsideQuery }, read: static reply => reply);

        Assert.Null(@object: outsideReply.Answer);
        // An edited source is only read; an edited project would be run.
        scratch.Replace(from: "++m_value", name: "src/Lib/Counter.cs", to: "--m_value");
        Assert.Equal(actual: (await AskConfinedAsync(scratch: scratch, query: scratch.References(name: "Counter"))).Answer!.ExitCode, expected: 0);
        // A generator's source is run too, inside the service.
        var generator = scratch.Read(name: "src/Gen/StampGenerator.cs");

        scratch.Write(name: "src/Gen/StampGenerator.cs", text: $"{generator}\n// edited\n");
        Assert.Contains(actualString: (await AskConfinedAsync(scratch: scratch, query: scratch.References(name: "Counter"))).NeedsBuild, expectedSubstring: "the generator Gen changed");
        scratch.Write(name: "src/Gen/StampGenerator.cs", text: generator);
        Assert.Equal(actual: (await AskConfinedAsync(scratch: scratch, query: scratch.References(name: "Counter"))).Answer!.ExitCode, expected: 0);
        scratch.Replace(from: "</Project>", name: "src/App/App.csproj", to: "<!-- --></Project>");
        var late = await AskConfinedAsync(scratch: scratch, query: scratch.References(name: "Counter"));

        Assert.Null(@object: late.Answer);
        Assert.Contains(actualString: late.NeedsBuild, expectedSubstring: "src/App/App.csproj changed");
        // Nor does it end the service for one.
        Assert.Null(@object: await StopConfinedAsync(scratch: scratch));
        Assert.False(condition: running.IsCompleted);
        await stop.CancelAsync();
        Assert.Equal(actual: await running, expected: 0);
    }

    public static TheoryData<int, string, long, bool, bool, string> Conditions => new() {
        // Idle seconds, holding, held of a limit of 100, strained, wanted, and what comes of it.
        { 0, nameof(CodeServiceHolding.Compiled), long.MaxValue, true, false, nameof(CodeServiceStep.Stay) },
        { 1, nameof(CodeServiceHolding.Compiled), 100, false, true, nameof(CodeServiceStep.Stay) },
        { 1, nameof(CodeServiceHolding.Compiled), 101, false, true, nameof(CodeServiceStep.Release) },
        { 1, nameof(CodeServiceHolding.Facts), 101, false, true, nameof(CodeServiceStep.Stay) },
        { 119, nameof(CodeServiceHolding.Compiled), 1, false, true, nameof(CodeServiceStep.Stay) },
        { 120, nameof(CodeServiceHolding.Compiled), 1, false, true, nameof(CodeServiceStep.Release) },
        { 120, nameof(CodeServiceHolding.Facts), 1, false, true, nameof(CodeServiceStep.Stay) },
        { 899, nameof(CodeServiceHolding.Facts), 1, false, true, nameof(CodeServiceStep.Stay) },
        { 900, nameof(CodeServiceHolding.Facts), 1, false, true, nameof(CodeServiceStep.Exit) },
        { 1, nameof(CodeServiceHolding.Compiled), 1, true, true, nameof(CodeServiceStep.Release) },
        { 59, nameof(CodeServiceHolding.Facts), 1, true, true, nameof(CodeServiceStep.Stay) },
        { 60, nameof(CodeServiceHolding.Facts), 1, true, true, nameof(CodeServiceStep.Exit) },
        { 1, nameof(CodeServiceHolding.Compiled), 1, false, false, nameof(CodeServiceStep.Exit) },
    };

    [MemberData(memberName: nameof(Conditions))]
    [Theory]
    public void AServiceYieldsToTheMachineAndToNobodyAsking(int idleSeconds, string holding, long held, bool strained, bool wanted, string step) =>
        Assert.Equal(actual: CodeServiceLifetime.Next(condition: new CodeServiceCondition(Held: held, Holding: Enum.Parse<CodeServiceHolding>(value: holding), Idle: TimeSpan.FromSeconds(seconds: idleSeconds), Limit: 100, Strained: strained, Wanted: wanted)).ToString(), expected: step);
    [Fact]
    public void AServiceCompilesAheadOnlyWhatItMayKeep() {
        Assert.True(condition: CodeServiceLifetime.MayWarm(limit: 1, strained: false, warm: 0));
        Assert.True(condition: CodeServiceLifetime.MayWarm(limit: 100, strained: false, warm: 100));
        Assert.False(condition: CodeServiceLifetime.MayWarm(limit: 100, strained: false, warm: 101));
        Assert.False(condition: CodeServiceLifetime.MayWarm(limit: 100, strained: true, warm: 0));
    }
    [Fact]
    public void ServicesOfSeveralCheckoutsShareWhatTheMachineCanSpare() {
        const long Gigabyte = (1L << 30);

        Assert.Equal(actual: CodeServiceLifetime.LimitOf(free: (16 * Gigabyte), held: 0), expected: (4 * Gigabyte));
        // Each grows until the rest is three times what it holds, so however many there are, some of the machine stays free.
        var free = (16 * Gigabyte);
        var held = new long[8];

        for (var round = 0; (round < 200); round++) {
            for (var service = 0; (service < held.Length); service++) {
                var next = CodeServiceLifetime.LimitOf(free: free, held: held[service]);

                free -= (next - held[service]);
                held[service] = next;
            }
        }
        Assert.InRange(actual: free, high: (16 * Gigabyte), low: (4 * Gigabyte));
    }

    // Asks as a process at low integrity would: the same user, trusted with less.
    private static Task<CodeServiceOutcome> AskConfinedAsync(CodeScratchSolution scratch, CodeQuery query) => ConfinedAsync(scratch: scratch, request: new CodeServiceRequest { Ask = query }, read: static reply => new CodeServiceOutcome(Answer: reply.Answer, NeedsBuild: reply.NeedsBuild));
    private static async Task<CodeServiceStatus?> StopConfinedAsync(CodeScratchSolution scratch) {
        try {
            return await ConfinedAsync(scratch: scratch, request: new CodeServiceRequest { Stop = true }, read: static reply => reply.Status);
        } catch (EndOfStreamException) {
            return null;
        }
    }
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static NamedPipeClientStream ConnectConfined(string name) {
        using var identity = WindowsIdentity.GetCurrent(desiredAccess: TokenAccessLevels.Duplicate | TokenAccessLevels.Query);

        Assert.True(condition: DuplicateTokenEx(access: 0x02000000, attributes: 0, duplicate: out var token, existing: identity.AccessToken, level: 2, type: 2));
        using (token) {
            var sid = new SecurityIdentifier(sddlForm: "S-1-16-4096");
            var bytes = new byte[sid.BinaryLength];

            sid.GetBinaryForm(binaryForm: bytes, offset: 0);
            unsafe {
                fixed (byte* pointer = bytes) {
                    var label = new MandatoryLabel { Attributes = 0x20, Sid = ((nint)pointer) };

                    Assert.True(condition: SetTokenInformation(information: &label, kind: 25, length: sizeof(MandatoryLabel), token: token));
                }
            }
            return WindowsIdentity.RunImpersonated(func: () => {
                var pipe = PipeTrust.Connect(name: name);

                pipe.Connect(timeout: ((int)TestLiveness.Bound.TotalMilliseconds));
                return pipe;
            }, safeAccessTokenHandle: token);
        }
    }
    private static async Task<T> ConfinedAsync<T>(CodeScratchSolution scratch, CodeServiceRequest request, Func<CodeServiceReply, T> read) {
        Assert.True(condition: OperatingSystem.IsWindows());
        await using var pipe = (OperatingSystem.IsWindows() ? ConnectConfined(name: CodeServiceWire.PipeOf(build: CodeServiceWire.Build, target: scratch.Target)) : throw new PlatformNotSupportedException());

        var record = CodeServiceRecord.Read(store: CodeWorkspace.StoreOf(root: scratch.Root))!;

        await CodeServiceWire.SendAsync(cancellationToken: Token, message: request with { Reader = record.Reader }, stream: pipe);
        while (true) {
            var reply = await CodeServiceWire.ReceiveAsync<CodeServiceReply>(cancellationToken: Token, stream: pipe);

            if (!reply.Working) { return read(arg: reply); }
        }
    }

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct MandatoryLabel {
        public nint Sid;
        public uint Attributes;
    }

    [LibraryImport(libraryName: "advapi32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool DuplicateTokenEx(SafeAccessTokenHandle existing, uint access, nint attributes, int level, int type, out SafeAccessTokenHandle duplicate);
    [LibraryImport(libraryName: "advapi32.dll", SetLastError = true)]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static unsafe partial bool SetTokenInformation(SafeAccessTokenHandle token, int kind, void* information, int length);
}
