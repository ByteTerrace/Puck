using System.CommandLine;
using Puck.Hosting;

namespace Puck.Cli.Host;

/// <summary>Runs one command while holding a shared machine-work lease.</summary>
public static class LeaseCommand {
    private static async Task<int> RunAsync(ParseResult parse, string verb, IReadOnlyList<string> names, Option<string> holder, Option<string> lane, Option<int> wait, Argument<string[]> arguments, TimeProvider clock, string? leaseRoot, Option<int>? settle, LeaseSettle? settleWait, HostAdmit? admit, CancellationToken cancellationToken, Option<bool>? exclusive = null) {
        var seconds = parse.GetValue(option: wait);
        var alone = ((exclusive is not null) && parse.GetValue(option: exclusive));
        var settled = ((settle is null) ? 0 : parse.GetValue(option: settle));
        var tokens = parse.GetValue(argument: arguments)!;

        // Resolved before the wait, so a command that cannot start never queues for the lease first.
        if (Program(refusal: out var refusal, tokens: tokens) is not { } program) {
            return CliExit.Refuse(verb: verb, what: tokens[0], why: refusal);
        }

        var directory = leaseRoot;

        if (directory is null) {
            directory = await CliLease.RootAsync(checkout: RepositoryPaths.RequireRoot(), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        }

        var named = parse.GetValue(option: lane);
        var checkout = (RepositoryPaths.FindRoot() ?? Environment.CurrentDirectory);
        var resolvedHolder = (parse.GetValue(option: holder) ?? (named ?? CliLease.LaneOf(checkout: checkout)));
        var bound = TimeSpan.FromSeconds(seconds: seconds);
        var started = clock.GetTimestamp();
        var held = new List<IDisposable>();
        CliLease? reservation = null;

        try {
            if (settleWait is not null) {
                reservation = await CliLease.AcquireQuietAsync(root: directory, holder: resolvedHolder, wait: bound, clock: clock, checkout: checkout, cancellationToken: cancellationToken, ancestor: ProcessInspection.IsAncestor, lane: named).ConfigureAwait(continueOnCapturedContext: false);
                held.Add(item: reservation);
            }
            // One wait bounds the whole acquisition: each lease gets what the earlier ones left.
            foreach (var name in ((settleWait is null) ? names : [])) {
                var remaining = TimeSpan.FromTicks(value: Math.Max(val1: 0, val2: (bound - clock.GetElapsedTime(startingTimestamp: started)).Ticks));

                held.Add(item: await LeasedAdmission.AcquireAsync(
                    root: directory, name: name, holder: resolvedHolder, lane: named,
                    admit: admit, checkout: checkout, step: $"{verb} {resolvedHolder}", device: (name == "gpu"), heavySuite: (name == "heavy"),
                    clock: clock, bound: remaining, progress: Console.Error, stage: null, cancellationToken: cancellationToken, exclusive: alone).ConfigureAwait(continueOnCapturedContext: false));
            }

            if ((settleWait is not null) && (settled > 0)) {
                var timeout = (bound + TimeSpan.FromSeconds(seconds: settled));
                var answer = await settleWait(TimeSpan.FromSeconds(seconds: settled), timeout, Console.Error, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

                if (answer.Refusal is { } why) {
                    return CliExit.Refuse(verb: verb, what: "--settle", why: why);
                }
                reservation!.RecordBaseline(baseline: answer.Baseline);
            }

            var run = await CliProcess.RunAsync(fileName: program, arguments: tokens.Skip(count: 1), capture: false, clock: clock, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

            return run.ExitCode;
        } finally {
            for (var index = (held.Count - 1); (index >= 0); index--) {
                held[index].Dispose();
            }
        }
    }
    // The program the caller's shell would have started, in full, so the operating system's own search (CommandPath) never
    // picks another. A path may name a program the lease's last holder is still building, so only a bare name must exist now.
    private static string? Program(string[] tokens, out string refusal) {
        var token = tokens[0];
        var found = CommandPath.Find(name: token);

        refusal = string.Empty;
        if (found is null) {
            if (CommandPath.IsPath(name: token)) { return Path.GetFullPath(path: token); }
            refusal = "no program on PATH has this name";
        } else if (CommandPath.IsBatch(program: found) && !CliProcess.BypassesBatch(fileName: found) && tokens.Skip(count: 1).Any(predicate: static argument => (argument.AsSpan().IndexOfAny(values: "\"%&|<>^!\r\n") >= 0))) {
            refusal = $"{found} is a batch file, and cmd.exe would reinterpret an argument holding one of \"%&|<>^!. Name the program it starts";
            found = null;
        }
        return found;
    }

    /// <summary>Renders every lease's holder and queue, as <c>puck lease list</c> prints them.</summary>
    /// <param name="clock">The clock hold and wait times are measured against.</param>
    /// <param name="root">The shared lease directory.</param>
    /// <returns>One line per lease (build, gpu, heavy), each followed by a line per waiter in admission order, then a line
    /// per idle start (<see cref="StartIdleness"/>).</returns>
    public static string Render(TimeProvider clock, string root) {
        var now = clock.GetUtcNow();
        var text = new System.Text.StringBuilder();

        if ((CliLease.RecordedProtocol(root: root) is var recorded) && (recorded > CliLease.Protocol)) {
            _ = text.Append(value: $"protocol: the lease directory records lease protocol {recorded}, and this CLI speaks {CliLease.Protocol}. {CliLease.ProtocolAdvice(root: root, recorded: recorded)}\n");
        }
        foreach (var name in new[] { "quiet", "build", "gpu", "heavy" }) {
            var state = CliLease.Inspect(name: name, now: now, root: root);

            _ = text.Append(value: name).Append(value: ((state.Holders.Count == 0) ? ": idle" : ": held by "));
            foreach (var (held, index) in state.Holders.Select(selector: static (held, index) => (held, index))) {
                _ = text.Append(value: ((index == 0) ? string.Empty : "; and by ")).Append(value: held.Holder).Append(value: " (lane ").Append(value: held.Lane).Append(value: ") for ").Append(value: Age(since: held.Since, now: now));
                if (held.Checkout is { } checkout) { _ = text.Append(value: " from ").Append(value: checkout); }
                if (held.Exclusive && (name is "gpu" or "heavy")) { _ = text.Append(value: ", exclusive"); }
                if (!held.Alive) { _ = text.Append(value: ", stale: no process holds its lock"); }
            }
            _ = text.Append(value: ((state.Queue.Count == 0) ? "\n" : $"; {state.Queue.Count} queued\n"));
            foreach (var (ticket, index) in state.Queue.OrderBy(keySelector: static ticket => ticket.Ahead).ThenBy(keySelector: static ticket => ticket.Id, comparer: StringComparer.Ordinal).Select(selector: static (ticket, index) => (ticket, index))) {
                _ = text.Append(value: $"  {(index + 1)}. {ticket.Holder} (lane {ticket.Lane}){((ticket.Checkout is null) ? string.Empty : $" from {ticket.Checkout}")} waiting {Age(since: ticket.Since, now: now)}; lane {ticket.Position} of {ticket.Lanes} in the round, {ticket.Ahead} ahead{(ticket.AdmissionBlocked ? "; waiting for host capacity" : string.Empty)}\n");
            }
        }
        foreach (var start in IdleStarts(root: root)) {
            _ = text.Append(value: $"idle start: {start.Kind} PID {start.ProcessId} has used no CPU for {Age(since: start.Since, now: now)}; admission no longer waits for it to give up the device or the heavy lease\n");
        }
        return text.ToString();
    }

    // The tracked starts running that have gone idle, oldest first; reading them removes nothing, so listing stays a read.
    private static IEnumerable<IdleStart> IdleStarts(string root) =>
        StartIdleness.Among(root: root, running: new Dictionary<int, long>(), prune: false).Values.OrderBy(keySelector: static start => start.Since).ThenBy(keySelector: static start => start.ProcessId);

    /// <summary>Writes every lease's holder and queue as <c>puck lease list --json</c> does: one record per lease, in the
    /// order <see cref="Render"/> prints them.</summary>
    /// <param name="clock">The clock hold and wait times are measured against.</param>
    /// <param name="root">The shared lease directory.</param>
    /// <param name="output">The JSON-lines output the records go to.</param>
    public static void WriteRecords(TimeProvider clock, string root, CliJsonLines output) {
        var now = clock.GetUtcNow();

        foreach (var name in new[] { "quiet", "build", "gpu", "heavy" }) {
            var state = CliLease.Inspect(name: name, now: now, root: root);
            var queue = new System.Text.Json.Nodes.JsonArray();

            foreach (var ticket in state.Queue.OrderBy(keySelector: static ticket => ticket.Ahead).ThenBy(keySelector: static ticket => ticket.Id, comparer: StringComparer.Ordinal)) {
                queue.Add(item: new System.Text.Json.Nodes.JsonObject {
                    ["holder"] = ticket.Holder,
                    ["lane"] = ticket.Lane,
                    ["checkout"] = ticket.Checkout,
                    ["since"] = ticket.Since,
                    ["ahead"] = ticket.Ahead,
                    ["position"] = ticket.Position,
                    ["lanes"] = ticket.Lanes,
                    ["admissionBlocked"] = ticket.AdmissionBlocked,
                });
            }

            var holders = new System.Text.Json.Nodes.JsonArray();

            foreach (var held in state.Holders) {
                holders.Add(item: new System.Text.Json.Nodes.JsonObject {
                    ["holder"] = held.Holder,
                    ["lane"] = held.Lane,
                    ["checkout"] = held.Checkout,
                    ["since"] = held.Since,
                    ["alive"] = held.Alive,
                    ["exclusive"] = held.Exclusive,
                });
            }
            output.Write(record: new System.Text.Json.Nodes.JsonObject {
                ["lease"] = name,
                ["holder"] = state.Holder,
                ["lane"] = state.Lane,
                ["checkout"] = state.Checkout,
                ["since"] = state.Since,
                ["alive"] = ((state.Holder is null) ? null : state.HolderAlive),
                ["holders"] = holders,
                ["queue"] = queue,
                ["recordedProtocol"] = CliLease.RecordedProtocol(root: root),
                ["protocol"] = CliLease.Protocol,
            });
        }
        foreach (var start in IdleStarts(root: root)) {
            output.Write(record: new System.Text.Json.Nodes.JsonObject {
                ["idleStart"] = start.Kind.ToString(),
                ["processId"] = start.ProcessId,
                ["since"] = start.Since,
            });
        }
    }

    private static string Age(DateTimeOffset? since, DateTimeOffset now) {
        if (since is not { } at) { return "an unknown time"; }
        var age = (now - at);

        if (age < TimeSpan.Zero) { age = TimeSpan.Zero; }
        return ((age.TotalHours >= 1) ? $"{((int)age.TotalHours)}h {age.Minutes}m" : ((age.TotalMinutes >= 1) ? $"{age.Minutes}m {age.Seconds}s" : $"{age.Seconds}s"));
    }
    // puck lease load: one reading (or, with --watch, a reading every interval) judged by the thresholds admission itself
    // uses, printed as a line on each transition.
    private static int Load(Func<HostSample> read, bool watch, int interval, int window, bool json, CancellationToken cancellationToken) {
        using var records = CliJsonLines.Open(json: json);
        var thresholds = HostLoadThresholds.ThisMachine;
        var spacing = TimeSpan.FromSeconds(seconds: interval);
        // One reading judges its own CPU figure; a watch judges the mean over the last --window readings.
        var monitor = new HostLoadMonitor(cpuSamples: (watch ? window : 1), thresholds: thresholds);

        _ = ReadingHistory.Start();

        do {
            var opened = System.Diagnostics.Stopwatch.GetTimestamp();
            var sample = read();
            var lines = monitor.Observe(sample: sample);
            // What other processes used over the reading's own second, so a reading taken beside other work says so.
            var provenance = ReadingProvenance.Since(from: opened, settled: SettledEnds.NotApplicable, timing: false);

            if (records is null) {
                foreach (var line in lines) {
                    Console.Out.WriteLine(value: line);
                }
                if (lines.Count > 0) {
                    foreach (var start in (sample.Starts ?? [])) {
                        Console.Out.WriteLine(value: FormattableString.Invariant(formattable: $"start {start.Kind} {start.Id}: cpu={start.CpuSeconds:0.0}s{start.IdleNote}"));
                    }
                    Console.Out.WriteLine(value: $"provenance: {provenance}");
                }
            } else if (lines.Count > 0) {
                records.Write(record: new System.Text.Json.Nodes.JsonObject {
                    ["at"] = sample.At,
                    ["cpuPercent"] = Finite(value: monitor.CpuMean),
                    ["freeRamGb"] = Finite(value: sample.FreeRamGb),
                    ["freeDiskGb"] = Finite(value: sample.FreeDiskGb),
                    ["starts"] = new System.Text.Json.Nodes.JsonArray([.. (sample.Starts ?? []).Select(selector: static start => new System.Text.Json.Nodes.JsonObject {
                        ["id"] = start.Id,
                        ["kind"] = start.Kind.ToString(),
                        ["cpuSeconds"] = Finite(value: start.CpuSeconds),
                        ["idleSince"] = start.IdleSince,
                    })]),
                    ["reuseNodes"] = sample.ReuseNodes,
                    ["gpuHolder"] = sample.GpuHolder,
                    ["deviceTotalGb"] = Finite(value: sample.DeviceTotalGb),
                    ["deviceUsedGb"] = Finite(value: sample.DeviceUsedGb),
                    ["heavyTestHolder"] = sample.HeavyTestHolder,
                    ["admission"] = monitor.Admission,
                    ["thresholds"] = new System.Text.Json.Nodes.JsonObject {
                        ["capacityCpuPercent"] = thresholds.CapacityCpuPercent,
                        ["pressureDiskGb"] = thresholds.PressureDiskGb,
                        ["deviceFullPercent"] = thresholds.DeviceFullPercent,
                    },
                    ["provenance"] = provenance.ToJson(),
                });
            }

            Console.Out.Flush();

            if (watch && !cancellationToken.WaitHandle.WaitOne(timeout: spacing)) {
                continue;
            }

            break;
        } while (true);

        return (cancellationToken.IsCancellationRequested
            ? CliExit.Cancelled
            : CliExit.Success);
    }
    private static double? Finite(double value) => (double.IsFinite(d: value) ? Math.Round(digits: 1, value: value) : null);
    private static Command CreateLoad(Func<HostSample>? read) {
        var thresholds = HostLoadThresholds.ThisMachine;
        var jsonOption = CliOptions.Json(description: "Write one JSON object per transition reading: at, cpuPercent (window mean), freeRamGb, freeDiskGb, starts (each with its id, kind, cpuSeconds and idleSince), reuseNodes, gpuHolder, deviceTotalGb, deviceUsedGb, heavyTestHolder, admission, thresholds (capacityCpuPercent, pressureDiskGb, deviceFullPercent) and provenance; an unreported figure is null.");
        var watchOption = new Option<bool>(name: "--watch") { Description = "Keep reading every --interval seconds and print a line on each transition, until cancelled." };
        var intervalOption = CliOptions.Count(defaultValue: 10, description: "Seconds between readings with --watch.", minimum: 1, name: "--interval");
        var windowOption = CliOptions.Count(defaultValue: 6, description: "Readings the CPU mean covers with --watch; CAPACITY waits until that many exist.", minimum: 1, name: "--window");
        var command = new Command(
            description: "Read the machine's CPU, disk and GPU as admission judges them: GPU busy|idle, PRESSURE, CAPACITY, LOADED.",
            name: "load"
        ) { watchOption, intervalOption, windowOption, jsonOption };

        command.Detail(detail: () => $"""
              Lines (each carries cpu=, freeRAM=, freeDisk= and reuseNodes=; freeRAM is a reading, which no admission judges):
                GPU busy (<process> <id>) | GPU idle   at the first reading and on every change after
                PRESSURE <why>                         free disk falls under the pressure threshold, and
                                                       again when the reasons change
                CAPACITY                               otherwise, the CPU mean under the capacity threshold,
                                                       once --window readings exist
                LOADED                                 otherwise, once --window readings exist: capacity ended
              One line per transition: a state that holds prints nothing more.
              Each transition also lists each live start (a World, a test-batch worker or a heavy test run): its kind,
              PID and CPU time, and "idle since <time>" when the start has used under HostIdleness.BusyCpuSeconds of CPU for
              HostIdleness.Plateau (a hung test run): a device start then no longer waits for it to give up the GPU, and a
              heavy suite no longer waits for it to exit. The mark is shared (lease list names it too); the verb never
              stops the process, which its owner decides.

              The thresholds are the ones every admission on this machine judges by (HostLoadThresholds.ThisMachine), the
              gate, affected, lease gpu and lease heavy, and the MCP World start, so a reading says what they would say:
              CAPACITY needs the CPU mean under {thresholds.CapacityCpuPercent:0.#}% (three logical processors idle, but never
              fewer than 40% of them nor more than half); PRESSURE is free disk under {thresholds.PressureDiskGb:0.#}GB; a
              device start beside a working device holder needs dedicated usage below {thresholds.DeviceFullPercent:0.##}% of capacity.
              On Windows, --json reports the busiest adapter's GPU Adapter Memory dedicated usage (deviceUsedGb)
              and the largest recorded capacity (deviceTotalGb) even when idle. An unmeasured GPU counts as full
              beside another holder. GPU busy names a holder even when another start has room.
              PRESSURE wins over CAPACITY within one reading. Free RAM gates no start.

              GPU work is a World that opens a device (Puck.World or Puck.World.dll), or a test host for {string.Join(separator: ", ", values: HostProcesses.DeviceTestAssemblies)}
              whose arguments can select a Gpu-trait test: a run carrying --filter-not-trait Category=Gpu is not. Builds,
              restores, MSBuild nodes, compilers and shells never are, and the verb never counts itself.
              reuseNodes counts MSBuild nodes left for reuse by a build or restore run without -nodeReuse:false.

              The readings are cheap operating-system queries: the verb starts no process and is never itself heavy or
              GPU work. Without --watch it takes one reading over one second and exits. Each printed reading ends with its
              provenance line: the CLI's build, the checkout, the machine and the CPU other processes used over the
              reading (foreign=), marked PARTIAL past Puck.Hosting.ForeignLoad's limit.

              Exit codes: 0 done; 2 refused (an interval or window below 1); 130 cancelled.
            """);
        command.Examples(
            "puck lease load",
            "puck lease load --watch"
        );
        command.SetAction(action: (parseResult, cancellationToken) => Task.Run(function: () => {
            var probe = ((read is null) ? new HostProbe(checkoutRoot: Environment.CurrentDirectory) : null);

            return Load(
                cancellationToken: cancellationToken,
                interval: parseResult.GetValue(option: intervalOption),
                json: parseResult.GetValue(option: jsonOption),
                read: (read ?? (() => probe!.Sample(firstInterval: TimeSpan.FromSeconds(seconds: 1), includeIdleDevice: true))),
                watch: parseResult.GetValue(option: watchOption),
                window: parseResult.GetValue(option: windowOption)
            );
        }, cancellationToken: cancellationToken));

        return command;
    }
    private static Command CreateQuiet(TimeProvider clock, string? leaseRoot, LeaseSettle settleWait) {
        var holder = CliOptions.Name(description: "Holder name recorded with all three leases; defaults to --lane or the checkout directory name.", name: "--holder", required: false);
        var lane = CliOptions.Name(description: "The lane admission rotates between; defaults to the first word of --holder.", name: "--lane");
        var wait = CliOptions.Count(defaultValue: ((int)CliLease.QuietWait.TotalSeconds), description: "Seconds to wait, in total, for the three leases, and again beyond --settle for the machine to go idle; zero refuses at once.", minimum: 0, name: "--wait");
        var settleOption = CliOptions.Count(defaultValue: 30, description: "Seconds the machine must stay idle after the leases are held, before the command runs; zero skips the wait.", minimum: 0, name: "--settle");
        var arguments = CliOptions.ForwardedCommand(description: "Executable and arguments after --; no shell expansion is performed.");
        var command = new Command(description: "Hold the heavy, build and gpu leases together, wait for an idle machine, then run the command: a settle window for timing measurements.", name: "quiet") { holder, lane, wait, settleOption, arguments };

        command.SetAction(action: (parse, cancellationToken) => RunAsync(arguments: arguments, cancellationToken: cancellationToken, clock: clock, holder: holder, lane: lane, leaseRoot: leaseRoot, names: QuietReservation.Drained, parse: parse, settle: settleOption, settleWait: settleWait, admit: null, verb: "lease quiet", wait: wait));
        command.Examples("puck lease quiet -- puck bench world worlds/debug/debug.puck");
        command.Detail(detail: (("Use: puck lease quiet [--holder <lane>] [--lane <lane>] [--wait <seconds>] [--settle <seconds>] -- <executable> <arguments...>\nQueues a priority measurement reservation before draining heavy (every holder of its shared slots), build and gpu. Once queued, no new grant is issued except to the quiet owner or a validated descendant: current holders finish without being stopped, and other waiters say they are waiting for the measurement window. CliLease.TryAcquire enforces this under admission.guard, the same lock used to register tickets; ordinary work retains lane rotation. --wait bounds acquisition in total, including current holders that do not finish, " + FormattableString.Invariant(formattable: $"{CliLease.QuietWait.TotalSeconds:0}")) + " seconds by default (CliLease.QuietWait: a queued reservation holds every other lane's new grants back, so it waits briefly); a timeout releases the reservation and every partial hold. Once all three are held, the sampler `puck lease load` reads waits for --settle idle seconds (default 30: no GPU work, no heavy test run and host capacity), bounded by --wait plus --settle after collecting the initial CPU sample window. --wait buys only extra time for load to clear; the full idle settle is available with --wait 0. The foreign load over that idle settle is recorded beside the reservation as its baseline (`quiet/baseline`), and every timing taken beneath it is judged by load above that baseline (Puck.Hosting.QuietWindow). Then the command runs. Nested sweep, World and build grants run inside the window. Every exit releases resources in reverse before the reservation.\nExit codes: the command's own; 2 refused (the leases or the idle settle did not come in time, or the command could not start); 130 cancelled, after the child tree is killed."));

        return command;
    }
    private static Command CreateList(TimeProvider clock, string? leaseRoot, string name, string description) {
        var listJson = CliOptions.Json(description: "Write one JSON object per lease: lease, holder, lane, checkout, since and alive of its first holder, holders (each holder's holder, lane, checkout, since, alive and exclusive), queue (each waiter's holder, lane, checkout, since, ahead, position and lanes), recordedProtocol and protocol.");
        var command = new Command(description: description, name: name) { listJson };

        command.SetAction(action: async (parse, cancellationToken) => {
            var directory = (leaseRoot ?? await CliLease.RootAsync(checkout: RepositoryPaths.RequireRoot(), cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false));

            using var json = CliJsonLines.Open(json: parse.GetValue(option: listJson));

            if (json is null) {
                Console.Out.Write(value: Render(clock: clock, root: directory));
            } else {
                WriteRecords(clock: clock, output: json, root: directory);
            }

            return CliExit.Success;
        });
        command.Examples($"puck lease {name}", $"puck lease {name} --json");
        command.Detail(detail: $"Use: puck lease {name} [--json]\nInspects .claude/leases/ without taking a ticket, dropping a dead ticket or writing rotation. Prunes stale quiet-holder metadata under its free exclusive guard, never unlinking the guard. Each of build, gpu and heavy prints idle, or its holders (lane, how long each has held the lease; gpu and heavy may have several) and then its live waiters in admission order: the rotation puts the oldest ticket of the lane served least recently first, so the order is the order the lease will be granted in. Each holder and waiter shows its holder, lane and the checkout it works in (when its CLI recorded one), and each waiter how long it has waited and its lane's turn among the queued lanes. Whether the holder is alive is read from the lease's guard lock, the lock that decides ownership: a holder file no process holds the lock for prints as stale, and the next acquisition replaces it. A lease a holder's descendants hold as a child of it is not shown.\nExit codes: 0 listed; 2 refused (no checkout, or its lease directory cannot be found).");

        return command;
    }

    /// <summary>Creates <c>puck lease</c>: the build, gpu, heavy, list, load, quiet and status subcommands.</summary>
    /// <param name="clock">The CLI clock.</param>
    /// <param name="leaseRoot">An explicit lease directory, or null for the main checkout's shared directory.</param>
    /// <param name="admit">The host admission <c>lease heavy</c> and <c>lease gpu</c> wait on through
    /// <see cref="LeasedAdmission"/> before they run the command; null for <see cref="HostAdmission.For"/>.</param>
    /// <param name="settle">How <c>lease quiet</c> tells the machine is idle; null for <see cref="HostQuiet"/>'s sampler.</param>
    /// <param name="read">Takes one reading for <c>lease load</c>; null for a <see cref="HostProbe"/> over the working
    /// directory.</param>
    /// <returns>The lease command.</returns>
    public static Command Create(TimeProvider clock, string? leaseRoot = null, HostAdmit? admit = null, LeaseSettle? settle = null, Func<HostSample>? read = null) {
        var admission = (admit ?? HostAdmission.For(clock: clock));
        var settleWait = (settle ?? ((period, timeout, progress, cancellationToken) => HostQuiet.SettleAsync(cancellationToken: cancellationToken, clock: clock, progress: progress, settle: period, timeout: timeout)));
        var root = new Command(description: "Share the machine between lanes: run a command under a World-build, GPU or heavy-work lease, or all three once the machine is idle; list who holds and waits; read the load admission judges.", name: "lease");

        _ = root.Examples(
            "puck lease build -- dotnet build src/Puck.Cli/Puck.Cli.csproj -c Release",
            "puck lease heavy -- dotnet test --project tests/Puck.Cli.Tests/Puck.Cli.Tests.csproj -c Release",
            "puck lease status"
        );

        foreach (var name in new[] { "build", "gpu", "heavy" }) {
            var holder = CliOptions.Name(description: "Holder name recorded with the holder process and acquisition time; defaults to --lane or the checkout directory name.", name: "--holder", required: false);
            var lane = CliOptions.Name(description: "The lane admission rotates between; defaults to the first word of --holder.", name: "--lane");
            var wait = CliOptions.Count(defaultValue: ((int)CliLease.DefaultWait.TotalSeconds), description: ((name == "build") ? "Seconds to wait for the lease before refusing (exit 2); zero refuses at once." : "Seconds to wait for the lease and host headroom before refusing (exit 2); zero refuses at once."), minimum: 0, name: "--wait");
            var exclusive = ((name is "gpu" or "heavy") ? new Option<bool>(name: "--exclusive") { Description = $"Run alone: wait for every other {name} holder to finish, and keep the lease from sharing while the command runs (a timing leg)." } : null);
            var arguments = CliOptions.ForwardedCommand(description: "Executable and arguments after --; no shell expansion is performed.");
            var command = new Command(description: $"Hold the {name} lease until the command exits or is cancelled.", name: name) { holder, lane, wait, arguments };

            if (exclusive is not null) { command.Options.Add(item: exclusive); }

            command.SetAction(action: (parse, cancellationToken) => RunAsync(admit: ((name is "heavy" or "gpu") ? admission : null), arguments: arguments, cancellationToken: cancellationToken, clock: clock, exclusive: exclusive, holder: holder, lane: lane, leaseRoot: leaseRoot, names: [name], parse: parse, settle: null, settleWait: null, verb: ("lease " + name), wait: wait));
            command.Examples(((name == "build")
                ? "puck lease build -- dotnet build src/Puck.Cli/Puck.Cli.csproj -c Release"
                : $"puck lease {name} -- dotnet test --project tests/Puck.Cli.Tests/Puck.Cli.Tests.csproj -c Release"));
            command.Detail(detail: (((((((("Use: puck lease " + name) + ((name is "heavy" or "gpu") ? " [--holder <lane>] [--lane <lane>] [--wait <seconds>] [--exclusive]" : " [--holder <lane>] [--lane <lane>] [--wait <seconds>]")) + " -- <executable> <arguments...>\nThe shared main checkout owns .claude/leases/. Waiters take tickets in .claude/leases/<name>.queue and are admitted by rotation between lanes (the first word of --holder, or --lane): the oldest ticket of the lane that held the lease least recently, first come, first served within a lane; a ticket of an exited process is dropped. An exclusive guard per slot proves ownership; stale metadata never prevents acquisition. --wait bounds the whole acquisition, ") + FormattableString.Invariant(formattable: $"{CliLease.DefaultWait.TotalSeconds:0}")) + " seconds by default (CliLease.DefaultWait, the wait every heavy verb takes).") + ((name is "heavy" or "gpu") ? ((" The ticket waits without a hold for host headroom, the admission `puck gate` uses and `puck lease load` reads (free disk" + ((name == "gpu") ? ", and GPU headroom: the GPU's dedicated video memory not full while another device holder is working" : ", and CPU under the capacity threshold while another heavy holder runs")) + "), within what --wait has left, and is refused (exit 2, ticket withdrawn) when it does not return. A fresh nonwaiting reading under the grant guard parks the same ticket again if headroom changed, without serving its lane; the wait lines go to standard error. The hold records whether it opens a device beside its holder, so other processes' admission waits for the device from the grant.") : string.Empty)) + ((name is "gpu" or "heavy") ? $" {((name == "gpu") ? "Device" : "Heavy")} holders share the lease, up to {LeaseFiles.SharedSlots} at once, while admission covers each new one; --exclusive waits for every other holder to finish and keeps the lease to itself (a timing leg), and a quiet window drains every holder." : string.Empty)) + "\nExit codes: the command's own; 2 refused (the lease or host headroom did not come within --wait, or the command could not start); 130 cancelled, after the child tree is killed and the lease released."));
            root.Subcommands.Add(item: command);
        }

        root.Subcommands.Add(item: CreateList(clock: clock, description: "Print each lease with its holder, lane and hold time, and its queue in admission order with each waiter's wait.", leaseRoot: leaseRoot, name: "list"));
        root.Subcommands.Add(item: CreateLoad(read: read));
        root.Subcommands.Add(item: CreateQuiet(clock: clock, leaseRoot: leaseRoot, settleWait: settleWait));
        root.Subcommands.Add(item: CreateList(clock: clock, description: "Same as 'lease list': print each lease with its holder, lane and hold time, and its queue in admission order.", leaseRoot: leaseRoot, name: "status"));

        return root;
    }
}
