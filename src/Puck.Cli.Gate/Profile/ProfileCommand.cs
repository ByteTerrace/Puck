using System.CommandLine;

namespace Puck.Cli.Profile;

/// <summary><c>puck profile</c>: what another .NET process holds and spends, read through its diagnostics port. <c>heap</c>
/// names the tenants of its heap from the runtime's own heap dump, <c>allocations</c> attributes its allocation by the
/// runtime's allocation samples, and <c>samples</c> attributes its threads' time by the runtime's sample profiler.</summary>
public static class ProfileCommand {
    private const string AllocationsVerb = "profile allocations";
    private const string HeapVerb = "profile heap";
    private const string SamplesVerb = "profile samples";

    private static int Heap(int processId, int minimumMebibytes, int depth, string? pathType) {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        HeapWalk walk;

        try {
            walk = ManagedHeapWalk.Run(depth: depth, minimumBytes: (((long)minimumMebibytes) << 20), pathType: pathType, processId: processId);
        } catch (Exception exception) when (exception is Microsoft.Diagnostics.NETCore.Client.ServerNotAvailableException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) {
            return CliExit.Refuse(verb: HeapVerb, what: $"--pid {processId}", why: exception.Message);
        }

        var named = walk.Tenants.Sum(selector: static tenant => tenant.Bytes);
        var loh = walk.LargeHeapBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unavailable";
        var committed = walk.LargeHeapCommittedBytes?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unavailable";

        Console.Out.WriteLine(value: FormattableString.Invariant($"[profile heap: pid={processId} collection={walk.Collection} live-objects={walk.Nodes} reused-types={walk.ReusedTypes} unresolved-types={walk.UnresolvedTypes} | large objects (at least {ManagedHeapWalk.LargeObjectBytes} bytes) objects={walk.Objects} bytes={walk.Bytes} loh-after-bytes={loh} loh-committed-bytes={committed} | tenants of at least {minimumMebibytes} MiB: {walk.Tenants.Count} holding {named} bytes | walk-ms={clock.ElapsedMilliseconds}"));
        foreach (var tenant in walk.Tenants) {
            Console.Out.WriteLine(value: FormattableString.Invariant($"tenant {System.Text.Json.JsonSerializer.Serialize(tenant.Type)} held-by={System.Text.Json.JsonSerializer.Serialize(tenant.Holder)} objects={tenant.Objects} bytes={tenant.Bytes} largest={tenant.Largest}"));
        }
        Console.Out.WriteLine(value: FormattableString.Invariant($"small objects (under {ManagedHeapWalk.LargeObjectBytes} bytes) bytes={walk.SmallBytes} of live={walk.LiveBytes} | groups of at least {minimumMebibytes} MiB by type and holders: {walk.SmallTenants.Count} holding {walk.SmallTenants.Sum(selector: static tenant => tenant.Bytes)} bytes"));
        foreach (var tenant in walk.SmallTenants) {
            Console.Out.WriteLine(value: FormattableString.Invariant($"small {System.Text.Json.JsonSerializer.Serialize(tenant.Type)} held-by={System.Text.Json.JsonSerializer.Serialize(tenant.Holder)} objects={tenant.Objects} bytes={tenant.Bytes}"));
        }
        if (pathType is not null) {
            Console.Out.WriteLine(value: FormattableString.Invariant($"retention paths of {System.Text.Json.JsonSerializer.Serialize(pathType)}: {walk.Paths.Sum(selector: static path => path.Objects)} objects along {walk.Paths.Count} paths"));
            foreach (var path in walk.Paths) {
                Console.Out.WriteLine(value: FormattableString.Invariant($"path objects={path.Objects} links={path.Links} chain={System.Text.Json.JsonSerializer.Serialize(path.Chain)}"));
            }
        }
        Console.Out.WriteLine(value: "The runtime wrote the heap during one blocking full collection with every managed thread suspended; the holder is the type of the first referrer found, or the kind of root, followed by that referrer's own first referrers to --depth.]");

        return CliExit.Success;
    }
    private static Command CreateHeap() {
        var pidOption = CliOptions.Count(description: "The .NET process to walk, such as a World's process id from puck_world_start.", minimum: 1, name: "--pid");

        pidOption.Required = true;
        var minimumOption = CliOptions.Count(defaultValue: 4, description: "Minimum combined MiB per object type and holder chain. Smaller groups count only in totals.", minimum: 0, name: "--min-mib");
        var depthOption = CliOptions.Count(defaultValue: 1, description: "How many first referrers to name above each tenant: 1 names its holder, 2 the holder's holder too, and so on.", minimum: 1, name: "--depth");
        var pathOption = new Option<string?>(name: "--path") { Description = "The full name of a type (such as Puck.World.Server.WorldServer) whose every live object is traced back to the root that keeps it." };
        var command = new Command(
            description: "Name the large object heap's tenants of another .NET process from the runtime's own heap dump.",
            name: "heap"
        ) { pidOption, minimumOption, depthOption, pathOption };

        command.Detail(detail: """
            Opens an EventPipe session on the process's diagnostics port with the runtime provider's heap-collect and
            heap-dump keywords. The runtime runs one blocking full collection with every managed thread suspended and
            writes each live object and root to the stream, which this process reads: the target pays the collection's
            pause and nothing else, and no engine process carries the trace-parsing package. The report gives the
            large object totals (objects of at least 85,000 bytes), the LOH size after that collection when
            reported by the runtime, committed pages of those ranges on Windows, and each tenant of at least --min-mib MiB by
            type and first holder (a referring object, a dependent handle's key or a root), with
            the largest object's bytes, then the small objects' total beside every live byte and each group of
            small objects of at least --min-mib MiB summed by type and chain of first referrers (to --depth, at most
            three), so the bytes the large tenants miss are named too. --depth names that holder's own first referrers too, as a chain
            (`A <- B <- C`), so an array a list or a dictionary holds is traced to the type that keeps the list.
            --path traces every live object of one type to the root that keeps it: one breadth-first pass from the
            dump's roots gives each object a referrer on a shortest path from a root, and each object's chain is
            printed root first (`root:Handle -> System.Object[] -> ... -> T`), objects sharing a chain of types counted
            together. Weak handles are not roots, since they keep nothing alive, and a conditional weak table's value
            is reached from its key, as the collector reaches it, so the chain names the strong path that keeps an
            object. A first-referrer chain stops inside a graph that refers to itself; this one reaches the root, so
            it names what keeps an object graph alive that should have been collected (a disposed host's server).
            Reading the stream takes seconds on a heap of a few gigabytes. Never attach during a frame-time reading:
            the pause is one long frame in the target's host.frames.

            Exit codes: 0 done; 2 refused (the process exposes no diagnostics port, or the runtime wrote no dump).
            """);
        command.SetAction(action: (parseResult, cancellationToken) => Task.Run(function: () => Heap(
            depth: parseResult.GetValue(option: depthOption),
            minimumMebibytes: parseResult.GetValue(option: minimumOption),
            pathType: parseResult.GetValue(option: pathOption),
            processId: parseResult.GetValue(option: pidOption)
        ), cancellationToken: cancellationToken));

        return command;
    }

    // The options both trace verbs take: a process to record or a trace already taken, and the window and thread read.
    private sealed class TraceOptions(string traceKinds, int seconds, string threadUnit, string focusDescription, string fromDescription) {
        public Option<int?> Pid { get; } = CliOptions.OptionalCount(description: "The .NET process to record, such as a World's process id from puck_world_start.", minimum: 1, name: "--pid");
        public Option<string?> Trace { get; } = new(name: "--trace") { Description = FormattableString.Invariant($"Read this .nettrace instead of recording one (a dotnet-trace {traceKinds} trace, or one --output kept).") };
        public Option<int> Seconds { get; } = CliOptions.Count(defaultValue: seconds, description: "Seconds to record with --pid.", minimum: 1, name: "--seconds");
        public Option<string?> Output { get; } = new(name: "--output") { Description = "Where to keep the recorded .nettrace; a temporary file by default." };
        public Option<int?> Thread { get; } = CliOptions.OptionalCount(description: FormattableString.Invariant($"Read only this thread's {threadUnit} (an id the report's thread lines name)."), minimum: 0, name: "--thread");
        public Option<string?> Focus { get; } = new(name: "--focus") { Description = focusDescription };
        public Option<double?> From { get; } = CliOptions.Amount(defaultValue: 0, description: fromDescription, minimum: 0, name: "--from");
        public Option<double?> To { get; } = CliOptions.Amount(defaultValue: double.MaxValue, description: "Read the trace up to this second.", minimum: 0, name: "--to");

        public void AddTo(Command command) {
            foreach (var option in (Option[])[Pid, Trace, Seconds, Output, Thread, Focus, From, To]) { command.Options.Add(item: option); }
        }
        public TraceRequest Read(ParseResult parseResult) => new(Focus: parseResult.GetValue(option: Focus), FromMs: ((parseResult.GetValue(option: From) ?? 0) * 1000),
            Output: parseResult.GetValue(option: Output), ProcessId: parseResult.GetValue(option: Pid), Seconds: parseResult.GetValue(option: Seconds),
            Thread: parseResult.GetValue(option: Thread), ToMs: ((parseResult.GetValue(option: To) ?? double.MaxValue) * 1000), Trace: parseResult.GetValue(option: Trace));
    }
    private sealed record TraceRequest(int? ProcessId, int Seconds, string? Trace, string? Output, int? Thread, string? Focus, double FromMs, double ToMs) {
        public string ThreadText => (Thread is { } thread ? thread.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) : "all");
    }

    // Records the process for the request's seconds (or takes the trace it names) and reads it. A refusal carries no
    // report and the exit to return.
    private static async Task<(TReport? Report, string Path, int Exit)> TakeTraceAsync<TReport>(string verb, string fileStem, TraceRequest request,
        Func<int, TimeSpan, string, CancellationToken, Task> collectAsync, Func<string, TReport> read, CancellationToken cancellationToken) where TReport : class {
        if ((request.ProcessId is null) == (request.Trace is null)) { return (null, "", CliExit.Refuse(verb: verb, what: "the trace", why: "name exactly one of --pid and --trace.")); }

        var path = request.Trace ?? Path.GetFullPath(path: (request.Output ?? Path.Combine(path1: Path.GetTempPath(), path2: FormattableString.Invariant($"{fileStem}-{request.ProcessId}-{Environment.TickCount64}.nettrace"))));

        try {
            if (request.ProcessId is { } pid) { await collectAsync(pid, TimeSpan.FromSeconds(seconds: request.Seconds), path, cancellationToken); }
            return (read(path), path, CliExit.Success);
        } catch (Exception exception) when (exception is Microsoft.Diagnostics.NETCore.Client.ServerNotAvailableException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException) {
            return (null, path, CliExit.Refuse(verb: verb, what: (request.ProcessId is { } id ? FormattableString.Invariant($"--pid {id}") : path), why: exception.Message));
        }
    }
    private static string Quote(string text) => string.Concat(str0: "\"", str1: text, str2: "\"");

    private static async Task<int> Allocations(TraceRequest request, int top, CancellationToken cancellationToken) {
        var (report, path, exit) = await TakeTraceAsync(cancellationToken: cancellationToken, collectAsync: AllocationTrace.CollectAsync, fileStem: "puck-allocations", request: request, verb: AllocationsVerb,
            read: path => AllocationTrace.Read(focus: request.Focus, fromMs: request.FromMs, path: path, thread: request.Thread, toMs: request.ToMs));

        if (report is null) { return exit; }

        static string Mib(long bytes) => FormattableString.Invariant($"{bytes / 1048576.0:0.0}MiB");
        var pauses = report.Collections.Where(static collection => collection.PauseMs > 0).ToArray();

        Console.Out.WriteLine(value: FormattableString.Invariant($"[profile allocations: trace={Quote(path)} thread={request.ThreadText} sampler={report.Sampler.ToString().ToLowerInvariant()} ticks={report.Ticks} sampled={Mib(report.Bytes)} large={Mib(report.LargeBytes)} seconds={report.Seconds:0.0} | collections gen0={report.Collections.Count(static c => c.Generation == 0)} gen1={report.Collections.Count(static c => c.Generation == 1)} gen2={report.Collections.Count(static c => c.Generation == 2)} pause-ms={pauses.Sum(static c => c.PauseMs):0.0} longest-ms={(pauses.Length == 0 ? 0 : pauses.Max(static c => c.PauseMs)):0.0}"));
        if (report.Sampler == AllocationSampler.None) {
            Console.Out.WriteLine(value: "unreadable: the trace holds neither GCAllocationTick nor AllocationSampled events, so it cannot see allocation; its zero bytes are no reading.");
        }
        foreach (var each in report.Threads.Take(count: top)) { Console.Out.WriteLine(value: FormattableString.Invariant($"thread {each.Id} {Mib(each.Bytes)} root={Quote(each.Root)}")); }
        foreach (var collection in report.Collections.Where(static c => (c.Generation > 1) || (c.PauseMs >= 50))) {
            Console.Out.WriteLine(value: FormattableString.Invariant($"collection #{collection.Index} gen{collection.Generation} {collection.Type} reason={collection.Reason} at-ms={collection.AtMs:0} pause-ms={collection.PauseMs:0.0}"));
        }
        foreach (var (type, bytes) in report.Types.Take(count: top)) { Console.Out.WriteLine(value: FormattableString.Invariant($"type {Mib(bytes)} {Quote(type)}")); }
        foreach (var site in report.Sites.Take(count: top)) {
            Console.Out.WriteLine(value: FormattableString.Invariant($"site {Mib(site.Bytes)} {Quote(site.Method)} types={string.Join(separator: ", ", values: site.Types.Take(count: 3).Select(pair => FormattableString.Invariant($"{pair.Key} {Mib(pair.Value)}")))}"));
        }
        foreach (var (pathText, bytes) in report.Paths.Take(count: top)) { Console.Out.WriteLine(value: FormattableString.Invariant($"path {Mib(bytes)} {pathText}")); }
        foreach (var (frame, bytes) in report.Frames.Take(count: (top * 2))) { Console.Out.WriteLine(value: FormattableString.Invariant($"beneath {Mib(bytes)} {Quote(frame)}")); }
        Console.Out.WriteLine(value: "The runtime samples about one allocation per 100 KB a thread allocates (GCAllocationTick, or AllocationSampled while a session in the process enables its sampling keyword); a site is the innermost engine frame of the sample's stack, and beneath counts each engine frame once a stack.]");

        return CliExit.Success;
    }
    private static Command CreateAllocations() {
        var trace = new TraceOptions(
            focusDescription: "Read only the ticks beneath an engine frame naming this text, and list the paths of callers from it outward.",
            fromDescription: "Read the trace from this second (the collection lines' at-ms over 1000), to look at one stall.",
            seconds: 20,
            threadUnit: "ticks",
            traceKinds: "gc-verbose"
        );
        var topOption = CliOptions.Count(defaultValue: 25, description: "How many threads, types and sites to list; twice as many frames.", minimum: 1, name: "--top");
        var command = new Command(
            description: "Attribute another .NET process's allocation to threads, types and call sites by the runtime's allocation ticks.",
            name: "allocations"
        );

        trace.AddTo(command: command);
        command.Options.Add(item: topOption);

        command.Detail(detail: """
            Records an EventPipe session on the process's diagnostics port with the runtime provider's GC keyword at
            verbose level (and loader, JIT and rundown events to name the code), or reads a trace already taken. The
            runtime raises an allocation tick each time a thread's allocations cross about 100 KB, with the type,
            the heap and the allocating stack; the report sums them by thread (each named by its outermost engine
            frame), by type, by call site (the innermost engine frame, so a collection's growth is charged to the
            code that added to it) and beneath each engine frame, and lists every gen2 collection and every pause of
            50 ms or more with its reason, and the allocating stacks (each tick's engine frames from its site
            outward, a few deep). --focus keeps the ticks beneath a named frame and lists the paths of callers
            from it outward instead. Ticks sample: a site under about 100 KB in the window may not appear. The target pays
            only the sampling, so a recording can run during a route, but its numbers are counts, not timings.

            Exit codes: 0 done; 2 refused (no diagnostics port, or the trace could not be read).
            """);
        command.SetAction(action: (parseResult, cancellationToken) => Allocations(
            cancellationToken: cancellationToken,
            request: trace.Read(parseResult: parseResult),
            top: parseResult.GetValue(option: topOption)
        ));

        return command;
    }

    private static async Task<int> Samples(TraceRequest request, int depth, int leaves, int top, CancellationToken cancellationToken) {
        var (report, path, exit) = await TakeTraceAsync(cancellationToken: cancellationToken, collectAsync: SampleTrace.CollectAsync, fileStem: "puck-samples", request: request, verb: SamplesVerb,
            read: path => SampleTrace.Read(depth: depth, focus: request.Focus, fromMs: request.FromMs, leaves: leaves, path: path, thread: request.Thread, toMs: request.ToMs));

        if (report is null) { return exit; }

        static string Share(long part, long whole) => FormattableString.Invariant($"{((whole == 0) ? 0 : ((100.0 * part) / whole)):0.0}%");

        Console.Out.WriteLine(value: FormattableString.Invariant($"[profile samples: trace={Quote(path)} focus={Quote(request.Focus ?? "")} thread={request.ThreadText} samples={report.Samples} focused={report.Focused} seconds={report.Seconds:0.0}"));
        foreach (var (id, samples, root) in report.Threads.Take(count: top)) { Console.Out.WriteLine(value: FormattableString.Invariant($"thread {id} {samples} root={Quote(root)}")); }
        foreach (var (callee, samples) in report.Callees.Take(count: top)) { Console.Out.WriteLine(value: FormattableString.Invariant($"{((leaves == 0) ? "callee" : "leaf")} {samples} {Share(samples, report.Focused)} {Quote(callee)}")); }
        Console.Out.WriteLine(value: "The sample profiler records each managed thread's stack about every millisecond, running or waiting; a share is of the samples beneath the focus frame.]");

        return CliExit.Success;
    }
    private static Command CreateSamples() {
        var trace = new TraceOptions(
            focusDescription: "Keep only the samples beneath a frame naming this text, such as WorldViewGraphHost.CompleteFootprints.",
            fromDescription: "Read the trace from this second.",
            seconds: 6,
            threadUnit: "samples",
            traceKinds: "cpu-sampling or thread-time"
        );
        var depthOption = CliOptions.Count(defaultValue: 1, description: "How many callee frames beneath the focus name each path.", minimum: 1, name: "--depth");
        var leavesOption = CliOptions.Count(defaultValue: 0, description: "Name each sample by this many of its innermost frames beneath the focus, innermost first, instead of by the callees beneath the focus: where the thread was and what called it.", minimum: 0, name: "--leaves");
        var topOption = CliOptions.Count(defaultValue: 25, description: "How many threads and callee paths to list.", minimum: 1, name: "--top");
        var command = new Command(
            description: "Attribute another .NET process's thread time beneath a frame to its callees by the runtime's sample profiler.",
            name: "samples"
        );

        trace.AddTo(command: command);
        command.Options.Add(item: depthOption);
        command.Options.Add(item: leavesOption);
        command.Options.Add(item: topOption);

        command.Detail(detail: """
            Records an EventPipe session on the process's diagnostics port with the runtime's sample profiler (and
            loader, JIT and rundown events to name the code), or reads a trace already taken. The profiler records
            each managed thread's stack about every millisecond, running or waiting, so a thread's samples beneath a
            frame are its share of wall time there. The report lists each thread's samples (named by its outermost
            engine frame), then, of the samples whose stack holds a frame naming --focus (its outermost such frame),
            the paths of --depth callees beneath it, with self for samples in the frame itself. --leaves names each
            such sample by its innermost frames instead, innermost first, so a copy or a clear is summed across every
            path that reached it and reads with its callers. Samples are counts: on a machine others share, read them
            as attribution, not timing.

            Exit codes: 0 done; 2 refused (no diagnostics port, or the trace could not be read).
            """);
        command.SetAction(action: (parseResult, cancellationToken) => Samples(
            cancellationToken: cancellationToken,
            depth: parseResult.GetValue(option: depthOption),
            leaves: parseResult.GetValue(option: leavesOption),
            request: trace.Read(parseResult: parseResult),
            top: parseResult.GetValue(option: topOption)
        ));

        return command;
    }

    /// <summary>Creates <c>puck profile</c>.</summary>
    /// <returns>The command.</returns>
    public static Command Create() =>
        new(
            description: "Profile another .NET process through its diagnostics port: its heap's tenants, its allocation, its threads' time.",
            name: "profile"
        ) { CreateAllocations(), CreateHeap(), CreateSamples() };
}
