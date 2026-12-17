using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Input.Devices;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>
/// Opens the controllers the <see cref="LinuxGamepadRule"/> reads through evdev, Xbox pads and Steam's virtual pads among
/// them, and lets go of each when it leaves or the rule gives it another path. It looks at the directory at the manager's
/// own cadence, and the connections it opens sleep until their controllers speak.
/// </summary>
internal sealed class EvdevGamepadSource : IGamepadAcquisitionSource {
    /// <summary>How often the directory is looked at.</summary>
    public const int RescanMilliseconds = 1500;

    private const int BatteryRescans = 20;     // a battery is read about every 30 seconds

    private static readonly WaitReason StopReason = new(Subsystem: "input", WaitsFor: "the evdev gamepad scan to stop");

    private readonly CancellationTokenSource m_cancellation = new();
    private readonly IInputClock m_clock;
    private readonly List<EvdevGamepadConnection> m_connections = [];
    private readonly Action<string>? m_diagnostics;
    private readonly LinuxGamepadDirectory m_directory;
    private readonly ILinuxGamepadSystem m_system;
    private readonly TimeProvider m_time;

    private bool m_disposed;
    private Task? m_loop;
    private volatile LinuxGamepadPlan m_plan = LinuxGamepadPlan.Empty;
    private int m_rescans;

    /// <summary>Creates the source.</summary>
    /// <param name="directory">The controllers present now, shared with the HID source.</param>
    /// <param name="system">The operating system.</param>
    /// <param name="clock">The capture clock that stamps each report's arrival.</param>
    /// <param name="time">The clock the scan and rumble run on.</param>
    /// <param name="diagnostics">The optional lifecycle diagnostic sink.</param>
    public EvdevGamepadSource(LinuxGamepadDirectory directory, ILinuxGamepadSystem system, IInputClock clock, TimeProvider time, Action<string>? diagnostics) {
        m_clock = clock;
        m_diagnostics = diagnostics;
        m_directory = directory;
        m_system = system;
        m_time = time;
    }

    /// <inheritdoc />
    public IReadOnlyList<GamepadNotice> Notices => m_plan.Notices;

    /// <inheritdoc />
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;
        m_cancellation.Cancel();

        // The connections still registered are the manager's to dispose; only the scan that could add another is stopped.
        if ((m_loop is { } loop) && (HostWaits.Wait(deadline: WaitDeadline.Synchronous(budget: TimeSpan.FromMilliseconds(milliseconds: 500)), reason: in StopReason, task: loop) == WaitOutcome.DeadlinePassed)) {
            m_diagnostics?.Invoke(obj: "[gamepad] the evdev scan did not stop within its teardown bound; continuing shutdown");
        }
    }
    /// <inheritdoc />
    [OffPool(reason: OffPoolReason.Io)]
    public void Start(IGamepadConnectionRegistry registry) {
        ArgumentNullException.ThrowIfNull(registry);

        m_loop = Task.Run(function: () => RunAsync(registry: registry));
    }

    private void Close(IGamepadConnectionRegistry registry, EvdevGamepadConnection connection) {
        registry.Unregister(connection: connection);
        connection.Dispose();
    }
    private void Open(IGamepadConnectionRegistry registry, EventGamepad pad) {
        // Gone, or its permissions moved, since the plan: the next plan says which.
        if (m_system.OpenEvent(pad: pad) is not { } device) {
            return;
        }

        var motion = ((pad.Motion is { } node) ? m_directory.OpenMotion(motion: node) : null);
        EvdevGamepadConnection? connection = null;

        try {
            connection = ((EvdevGamepadConnection)registry.Register(connectionFactory: playerIndex => new EvdevGamepadConnection(
                clock: m_clock,
                device: device,
                diagnostics: m_diagnostics,
                motion: motion,
                pad: pad,
                playerIndex: playerIndex,
                time: m_time
            )));
        } finally {
            if (connection is null) {
                motion?.Dispose();
                device.Dispose();
            }
        }

        m_connections.Add(item: connection);
        connection.Start();
    }
    private void ReadBatteries() {
        if ((m_connections.Count == 0) || ((m_rescans++ % BatteryRescans) != 0)) {
            return;
        }

        // A power supply has a lifetime of its own. Match the current plan each time, including a physical controller
        // that reappeared behind a virtual pad on a different port.
        var batteries = m_system.Batteries();

        foreach (var connection in m_connections) {
            var pad = m_plan.Events.First(predicate: current => IsSame(left: current, right: connection.Pad));
            var battery = batteries.FirstOrDefault(predicate: node => (node.Device == pad.PowerDevice));

            connection.ApplyPower(power: ((battery is null) ? GamepadPower.Unknown : m_system.ReadBattery(path: battery.Path)));
        }
    }
    private void Reconcile(IGamepadConnectionRegistry registry) {
        var plan = m_directory.Refresh();

        m_plan = plan;

        for (var index = (m_connections.Count - 1); (index >= 0); --index) {
            var connection = m_connections[index];

            if (
                connection.IsFaulted ||
                !plan.Events.Any(predicate: pad => IsSame(left: pad, right: connection.Pad))
            ) {
                m_connections.RemoveAt(index: index);
                Close(connection: connection, registry: registry);
            }
        }

        foreach (var pad in plan.Events) {
            if (m_connections.Find(match: open => IsSame(left: open.Pad, right: pad)) is not { } connection) {
                Open(pad: pad, registry: registry);
                m_rescans = 0;
            } else if (
                (pad.Motion is { } motion) &&
                (connection.MotionPath is null) &&
                (m_directory.OpenMotion(motion: motion) is { } link)
            ) {
                connection.ReplaceMotion(motion: link);
            }
        }

        ReadBatteries();
    }
    // The motion node is left out: it comes and goes with a suspend while the pad it serves plays on.
    private static bool IsSame(EventGamepad left, EventGamepad right) => (
        (left.Node.Path == right.Node.Path) &&
        (left.IdentityKey == right.IdentityKey) &&
        (left.Family == right.Family) &&
        (left.MayWrite == right.MayWrite) &&
        (left.Node.Access == right.Node.Access)
    );
    private async Task RunAsync(IGamepadConnectionRegistry registry) {
        try {
            using var timer = new PeriodicTimer(
                period: TimeSpan.FromMilliseconds(milliseconds: RescanMilliseconds),
                timeProvider: m_time
            );

            do {
                try {
                    Reconcile(registry: registry);
                } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                    m_diagnostics?.Invoke(obj: $"[gamepad] evdev scan failed: {exception.GetType().Name}: {exception.Message}");
                }
            } while (await timer.WaitForNextTickAsync(cancellationToken: m_cancellation.Token));
        } catch (OperationCanceledException) {
            // Expected on disposal.
        } catch (ObjectDisposedException) {
            // The manager went first; there is nobody left to feed.
        }
    }
}
