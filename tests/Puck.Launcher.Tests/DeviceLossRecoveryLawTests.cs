using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Windowing;
using Puck.Hosting;
using Puck.Testing;
using Xunit;

namespace Puck.Launcher.Tests;

/// <summary>
/// Both GPU hosts follow one device-loss policy (<see cref="DeviceLossRecovery"/>): a loss writes a
/// <c>[device-lost]</c> console line naming its reason, drains what it can, has the render root release its device
/// resources (which refuses an armed capture as <see cref="CaptureRequestSlot.DeviceLostReason"/>), and then rebuilds
/// the device; while it is absent the rebuild is owed, and each poll backs off towards the next attempt and tries it once
/// due, within the reacquire budget. The windowed host rebuilds through its presenter
/// (<see cref="PresenterDeviceRebuild"/>), the offscreen host through the <see cref="IDeviceRebuild"/> its activation
/// registers, and a real offscreen host is run over a root whose first frame loses the device. A run that gives up releases
/// the tree and refuses the armed capture first, the same as one that recovers. No GPU is involved; the
/// clock the budget is measured on is manual.
/// </summary>
public sealed class DeviceLossRecoveryLawTests {
    private const long HungReason = unchecked((int)0x887A0006);

    // Polls an owed rebuild to its end, as a host does once an iteration, and answers the last step and the polls taken.
    private static (DeviceRecoveryStep Step, int Polls) PollToEnd(DeviceLossRecovery recovery, DeviceRecoveryStep step) {
        var polls = 0;

        while (step == DeviceRecoveryStep.Pending) {
            step = recovery.Poll();
            polls++;
        }

        return (step, polls);
    }

    [Fact]
    public async Task ALossDrainsReleasesTheTreeThenRebuildsAndRefusesTheArmedCapture() {
        var rig = new Rig();
        var request = rig.Root.Arm();

        var recovered = rig.Recovery.Begin(
            deviceLost: new DeviceLostException(
                message: "hung",
                reasonCode: HungReason
            ),
            rebuild: rig.Rebuild
        );

        Assert.Equal(expected: DeviceRecoveryStep.Rebuilt, actual: recovered);
        Assert.False(condition: rig.Recovery.Pending);
        Assert.Equal(
            actual: rig.Log,
            expected: ["drain", "release", "rebuild"]
        );
        Assert.Equal(
            actual: Assert.Single(collection: rig.Lines),
            expected: "[device-lost] reason 0x887A0006; recovering (attempt 1/8): hung"
        );

        var refusal = Assert.IsType<DeviceLostException>(@object: (await request.Completion).Error);

        Assert.Equal(
            actual: refusal.Message,
            expected: CaptureRequestSlot.DeviceLostReason
        );
    }
    [Fact]
    public void AnAbsentDeviceIsOwedAndRebuiltByAPollOnceItReturnsWithinTheBudget() {
        var rig = new Rig(absentRebuilds: 3);

        var begun = rig.Recovery.Begin(
            deviceLost: new DeviceLostException(message: "removed"),
            rebuild: rig.Rebuild
        );

        Assert.Equal(expected: DeviceRecoveryStep.Pending, actual: begun);
        Assert.True(condition: rig.Recovery.Pending);
        Assert.Equal(expected: (DeviceRecoveryStep.Rebuilt, 3), actual: PollToEnd(recovery: rig.Recovery, step: begun));
        Assert.False(condition: rig.Recovery.Pending);
        Assert.Equal(
            actual: rig.Rebuild.Calls,
            expected: 4
        );
        Assert.Equal(
            actual: rig.Time.Slept,
            expected: (3 * DeviceLossRecovery.ReacquireBackoff)
        );
    }
    /// <summary>A poll holds its thread for no more than the backoff it is granted (on the pump, what the iteration's
    /// allowance leaves): one granted less than the time to the next attempt tries nothing and answers the rebuild still
    /// owed, so the host's control phase runs again before the attempt.</summary>
    [Fact]
    public void APollBeforeTheAttemptIsDueTriesNothing() {
        var granted = TimeSpan.FromMilliseconds(value: 50);
        var rig = new Rig(absentRebuilds: 1, grant: granted);

        Assert.Equal(expected: DeviceRecoveryStep.Pending, actual: rig.Recovery.Begin(deviceLost: new DeviceLostException(message: "removed"), rebuild: rig.Rebuild));
        for (var poll = 1; (poll < (DeviceLossRecovery.ReacquireBackoff / granted)); poll++) {
            Assert.Equal(expected: DeviceRecoveryStep.Pending, actual: rig.Recovery.Poll());
            Assert.Equal(expected: 1, actual: rig.Rebuild.Calls);
        }
        Assert.Equal(expected: DeviceRecoveryStep.Rebuilt, actual: rig.Recovery.Poll());
        Assert.Equal(expected: 2, actual: rig.Rebuild.Calls);
        Assert.Equal(expected: DeviceLossRecovery.ReacquireBackoff, actual: rig.Time.Slept);
    }
    [Fact]
    public void ADeviceThatDoesNotReturnWithinTheBudgetEndsTheRun() {
        var rig = new Rig(absentRebuilds: int.MaxValue);

        var (recovered, _) = PollToEnd(recovery: rig.Recovery, step: rig.Recovery.Begin(
            deviceLost: new DeviceLostException(message: "removed"),
            rebuild: rig.Rebuild
        ));

        Assert.Equal(expected: DeviceRecoveryStep.GaveUp, actual: recovered);
        Assert.False(condition: rig.Recovery.Pending);
        Assert.True(condition: (rig.Time.Slept >= DeviceLossRecovery.ReacquireBudget));
        Assert.True(condition: (rig.Time.Slept < (DeviceLossRecovery.ReacquireBudget + DeviceLossRecovery.ReacquireBackoff)));
    }
    [Fact]
    public void LossesSoonAfterEachRebuildEndTheRunPastTheCapAndStableFramesEndTheStreak() {
        var rig = new Rig();

        for (var loss = 0; (loss < DeviceLossRecovery.MaxConsecutiveRecoveries); loss++) {
            Assert.Equal(expected: DeviceRecoveryStep.Rebuilt, actual: rig.Recovery.Begin(
                deviceLost: new DeviceLostException(message: "removed"),
                rebuild: rig.Rebuild
            ));
            // A rebuilt device that renders a frame and is lost again has not recovered.
            rig.Recovery.NoteFrameProduced();
        }

        Assert.Equal(
            actual: rig.Lines[1],
            expected: "[device-lost] reason 0x00000000; recovering (attempt 2/8, 1 frame(s) after the previous rebuild): removed"
        );
        Assert.Equal(expected: DeviceRecoveryStep.GaveUp, actual: rig.Recovery.Begin(
            deviceLost: new DeviceLostException(message: "removed"),
            rebuild: rig.Rebuild
        ));

        for (var frame = 0; (frame < DeviceLossRecovery.StableFrames); frame++) {
            rig.Recovery.NoteFrameProduced();
        }

        Assert.Equal(
            actual: rig.Recovery.Streak,
            expected: 0
        );
        Assert.Equal(expected: DeviceRecoveryStep.Rebuilt, actual: rig.Recovery.Begin(
            deviceLost: new DeviceLostException(message: "removed"),
            rebuild: rig.Rebuild
        ));
    }
    /// <summary>A host with nothing to rebuild through ends the run, but only after the tree is drained and released,
    /// so a capture armed at the loss is refused with the device-loss reason rather than left to end unserved or to meet
    /// a disposed tree.</summary>
    [Fact]
    public async Task AHostWithNothingToRebuildThroughReleasesTheTreeAndRefusesTheArmedCaptureBeforeEndingTheRun() {
        var rig = new Rig();
        var request = rig.Root.Arm();

        var recovered = rig.Recovery.Begin(
            deviceLost: new DeviceLostException(message: "removed"),
            rebuild: null
        );

        Assert.Equal(expected: DeviceRecoveryStep.GaveUp, actual: recovered);
        Assert.Equal(
            actual: rig.Log,
            expected: ["drain", "release"]
        );
        _ = Assert.Single(collection: rig.Lines);
        Assert.Equal(
            actual: Assert.IsType<DeviceLostException>(@object: (await request.Completion).Error).Message,
            expected: CaptureRequestSlot.DeviceLostReason
        );
    }
    /// <summary>The loss past the consecutive cap ends the run the same way: drained, released and the armed capture
    /// refused, with no rebuild attempted.</summary>
    [Fact]
    public async Task TheLossPastTheCapReleasesTheTreeAndRefusesTheArmedCaptureWithoutARebuild() {
        var rig = new Rig();

        for (var loss = 0; (loss < DeviceLossRecovery.MaxConsecutiveRecoveries); loss++) {
            Assert.Equal(expected: DeviceRecoveryStep.Rebuilt, actual: rig.Recovery.Begin(
                deviceLost: new DeviceLostException(message: "removed"),
                rebuild: rig.Rebuild
            ));
        }

        var request = rig.Root.Arm();
        var rebuilds = rig.Rebuild.Calls;

        rig.Log.Clear();

        Assert.Equal(expected: DeviceRecoveryStep.GaveUp, actual: rig.Recovery.Begin(
            deviceLost: new DeviceLostException(message: "removed"),
            rebuild: rig.Rebuild
        ));
        Assert.Equal(
            actual: rig.Log,
            expected: ["drain", "release"]
        );
        Assert.Equal(
            actual: rig.Rebuild.Calls,
            expected: rebuilds
        );
        Assert.Equal(
            actual: Assert.IsType<DeviceLostException>(@object: (await request.Completion).Error).Message,
            expected: CaptureRequestSlot.DeviceLostReason
        );
    }
    [Fact]
    public void TheWindowedHostRebuildsThroughItsPresenterOnTheWindowsSurface() {
        var rig = new Rig();
        var presenter = new RecoverablePresenter(log: rig.Log);

        var recovered = rig.Recovery.Begin(
            deviceLost: new DeviceLostException(message: "removed"),
            rebuild: new PresenterDeviceRebuild(
                Binding: default,
                Height: 600U,
                Presenter: presenter,
                Width: 800U
            )
        );

        Assert.Equal(expected: DeviceRecoveryStep.Rebuilt, actual: recovered);
        Assert.Equal(
            actual: rig.Log,
            expected: ["drain", "release", "recover 800x600"]
        );
    }
    [Fact]
    public async Task TheOffscreenHostRecoversThroughItsRegisteredRebuildAndProducesAgain() {
        var log = new List<string>();
        var root = new LosingRoot(log: log);
        var time = new ManualTime();
        var rebuild = new ScriptedRebuild(
            absentRebuilds: 0,
            time: time,
            log: log
        );
        var builder = Host.CreateApplicationBuilder(settings: new HostApplicationBuilderSettings {
            DisableDefaults = true,
        });

        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Services.AddSingleton(implementationInstance: new LauncherOptions {
            ExitAfter = TimeSpan.FromMilliseconds(value: 300),
        });
        builder.Services.AddSingleton(implementationInstance: new OffscreenRenderOptions(
            height: 32U,
            width: 32U
        ));
        builder.Services.AddSingleton<IRenderRoot>(implementationInstance: root);
        builder.Services.AddSingleton<IDeviceRebuild>(implementationInstance: rebuild);
        builder.Services.AddLauncherOffscreenTerminal();

        using var host = builder.Build();
        var pump = host.Services.GetServices<IHostedService>().OfType<OffscreenTickHostedService>().Single();

        await WindowedHostFixture.RunAsync(host: host);

        Assert.False(condition: pump.ExecuteTask!.IsFaulted);
        Assert.Equal(
            actual: log.Take(count: 2),
            expected: ["release", "rebuild"]
        );
        Assert.Equal(
            actual: rebuild.Calls,
            expected: 1
        );
        Assert.True(condition: (root.FramesAfterLoss > 0));

        var refusal = Assert.IsType<DeviceLostException>(@object: (await root.Request.Completion).Error);

        Assert.Equal(
            actual: refusal.Message,
            expected: CaptureRequestSlot.DeviceLostReason
        );
    }
    /// <summary>The operator's <c>gpu.faults lose 2</c>: the offscreen host counts each frame against the faults, the
    /// second loses the device on a healthy root, and the host recovers through its registered rebuild exactly as from
    /// a real loss, refusing the capture armed at it, and renders on.</summary>
    [Fact]
    public async Task AnArmedLossLosesTheDeviceOnItsFrameAndTheOffscreenHostRecovers() {
        var log = new List<string>();
        var root = new ArmedRoot(log: log);
        var request = root.Arm();
        var time = new ManualTime();
        var rebuild = new ScriptedRebuild(
            absentRebuilds: 0,
            time: time,
            log: log
        );
        var faults = new GpuCreationFaults();
        var builder = Host.CreateApplicationBuilder(settings: new HostApplicationBuilderSettings {
            DisableDefaults = true,
        });

        faults.ArmLoss(nth: 2);
        builder.Services.AddSingleton<TimeProvider>(time);
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(implementationInstance: new LauncherOptions {
            ExitAfter = TimeSpan.FromMilliseconds(value: 300),
        });
        builder.Services.AddSingleton(implementationInstance: new OffscreenRenderOptions(
            height: 32U,
            width: 32U
        ));
        builder.Services.AddSingleton<IRenderRoot>(implementationInstance: root);
        builder.Services.AddSingleton<IDeviceRebuild>(implementationInstance: rebuild);
        builder.Services.AddSingleton(implementationInstance: faults);
        builder.Services.AddLauncherOffscreenTerminal();

        using var host = builder.Build();
        var pump = host.Services.GetServices<IHostedService>().OfType<OffscreenTickHostedService>().Single();

        await WindowedHostFixture.RunAsync(host: host);

        Assert.False(condition: pump.ExecuteTask!.IsFaulted);
        Assert.Equal(
            actual: log,
            expected: ["release", "rebuild"]
        );
        Assert.False(condition: faults.TryGetArmedLoss(remaining: out _, removes: out _));
        Assert.True(condition: (faults.FramesSeen > 2L));
        Assert.Equal(
            actual: Assert.IsType<DeviceLostException>(@object: (await request.Completion).Error).Message,
            expected: CaptureRequestSlot.DeviceLostReason
        );
    }

    /// <summary>The operator's <c>gpu.faults remove</c>: a host's frame count removes the device its context publishes
    /// for real, throwing nothing itself, when that device can be removed, and loses it as a synthetic loss naming why
    /// when it cannot (a device that is no <see cref="IGpuDeviceRemoval"/>, or no device at all).</summary>
    [Fact]
    public void AnArmedRemovalRemovesTheDeviceTheHostPublishesOrLosesItWhenItCannot() {
        var log = new List<string>();
        var faults = new GpuCreationFaults();
        var removable = new DeviceHostContext(device: new RemovableDevice(log: log));

        faults.ArmLoss(nth: 1, remove: true);
        Assert.True(condition: faults.TryGetArmedLoss(remaining: out _, removes: out var removes));
        Assert.True(condition: removes);
        DeviceLossRecovery.CountFrame(faults: faults, rootHostContext: removable);
        Assert.Equal(actual: log, expected: ["remove"]);

        DeviceLossRecovery.CountFrame(faults: null, rootHostContext: removable);
        faults.ArmLoss(nth: 1, remove: true);

        var loss = Assert.Throws<DeviceLostException>(testCode: () => DeviceLossRecovery.CountFrame(
            faults: faults,
            rootHostContext: new DeviceHostContext(device: new DrainLoggingDevice(log: log))
        ));

        Assert.Contains(expectedSubstring: "could not remove the device", actualString: loss.Message);
        faults.ArmLoss(nth: 1, remove: true);
        _ = Assert.Throws<DeviceLostException>(testCode: () => DeviceLossRecovery.CountFrame(faults: faults, rootHostContext: new NoDeviceHostContext()));
        Assert.Equal(actual: log, expected: ["remove"]);
    }

    // A policy over recording fakes: a published device whose drain is logged, a render root holding a capture slot,
    // a rebuild that reports the device absent a set number of times, and a manual clock that each backoff advances by
    // what it asks, or by at most `grant`, as the pump's allowance clips a backoff.
    private sealed class Rig {
        public Rig(int absentRebuilds = 0, TimeSpan? grant = null) {
            Log = [];
            Lines = [];
            Root = new ArmedRoot(log: Log);
            Rebuild = new ScriptedRebuild(
                absentRebuilds: absentRebuilds,
                log: Log
            );
            Time = new ManualTime();

            var time = Time;

            Recovery = new DeviceLossRecovery(
                backoff: ((grant is { } most) ? left => time.Sleep(duration: ((left < most) ? left : most)) : time.Sleep),
                logger: NullLogger.Instance,
                root: Root,
                rootHostContext: new DeviceHostContext(device: new DrainLoggingDevice(log: Log)),
                time: Time,
                writeLine: Lines.Add
            );
        }

        public List<string> Lines { get; }
        public List<string> Log { get; }
        public ScriptedRebuild Rebuild { get; }
        public DeviceLossRecovery Recovery { get; }
        public ArmedRoot Root { get; }
        public ManualTime Time { get; }
    }
    private sealed class ManualTime : TimeProvider {
        private long m_now;

        public TimeSpan Slept => TimeSpan.FromTicks(value: m_now);
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => m_now;
        public void Sleep(TimeSpan duration) => m_now += duration.Ticks;
    }
    private sealed class ScriptedRebuild(int absentRebuilds, List<string> log, ManualTime? time = null) : IDeviceRebuild {
        private int m_absent = absentRebuilds;

        public int Calls { get; private set; }

        public void Rebuild() {
            Calls++;
            log.Add(item: "rebuild");
            // The pump can lose a whole second to rebuilding before it gets to the next frame.
            time?.Sleep(TimeSpan.FromSeconds(1));

            if (m_absent > 0) {
                m_absent--;

                throw new DeviceLostException(message: "the adapter is still absent");
            }
        }
    }
    private sealed class RecoverablePresenter(List<string> log) : IDeviceLostRecoverable {
        public void RecoverFromDeviceLoss(NativeSurfaceBinding binding, uint width, uint height) =>
            log.Add(item: $"recover {width}x{height}");
    }
    // A render root holding one capture slot, as a capture-capable node does, and refusing it on a loss.
    private sealed class ArmedRoot(List<string> log) : IRenderRoot {
        private readonly CaptureRequestSlot m_slot = new();

        public FrameCaptureRequest Arm() {
            var request = new FrameCaptureRequest(path: "capture.png");

            m_slot.Arm(
                pendingPath: null,
                request: request
            );

            return request;
        }
        public void Dispose() { }
        public void OnDeviceLost() {
            log.Add(item: "release");
            m_slot.RefuseForDeviceLoss();
        }
        public RootFrame ProduceFrame(in FrameContext context) => default;
    }
    // An offscreen render root whose first frame loses the device with a capture armed; every later frame is produced.
    private sealed class LosingRoot : IRenderRoot {
        private readonly List<string> m_log;
        private readonly CaptureRequestSlot m_slot = new();

        private bool m_lost;

        public LosingRoot(List<string> log) {
            m_log = log;
            Request = new FrameCaptureRequest(path: "capture.png");
            m_slot.Arm(
                pendingPath: null,
                request: Request
            );
        }

        public int FramesAfterLoss { get; private set; }
        public FrameCaptureRequest Request { get; }

        public void Dispose() { }
        public void OnDeviceLost() {
            m_log.Add(item: "release");
            m_slot.RefuseForDeviceLoss();
        }
        public RootFrame ProduceFrame(in FrameContext context) {
            if (!m_lost) {
                m_lost = true;

                throw new DeviceLostException(message: "the first frame lost the device");
            }

            FramesAfterLoss++;

            return default;
        }
    }
    private sealed class DeviceHostContext(IGpuDeviceContext device) : IHostContext {
        public bool HoldsCapability<TCapability>(out TCapability capability) where TCapability : class {
            capability = null!;

            return false;
        }
        public bool TryResolveCapability<TCapability>(out TCapability capability) where TCapability : class {
            capability = ((device as TCapability)!);

            return (capability is not null);
        }
    }
    private sealed class DrainLoggingDevice(List<string> log) : IGpuDeviceContext {
        public long AdapterLuid => 0L;
        public GpuDeviceCapabilities? Capabilities => null;
        public GpuDeviceIdentity? Identity => null;
        public GpuMemoryProfile MemoryProfile => default;
        public GpuMemoryReading MemoryReading => GpuMemoryReading.Absent;
        public void RefreshMemoryReading() { }
        // An empty retirement, which the loss drains; every other service refuses.
        public GpuDeviceServices Services { get; } = new RefusingGpuDevice().Services;

        // A removed device's drain throws, which the policy tolerates.
        public void WaitIdle() {
            log.Add(item: "drain");

            throw new DeviceLostException(message: "the device is removed");
        }
    }
    // A device that removes itself on request, logging it.
    private sealed class RemovableDevice(List<string> log) : IGpuDeviceContext, IGpuDeviceRemoval {
        public long AdapterLuid => 0L;
        public GpuDeviceCapabilities? Capabilities => null;
        public GpuDeviceIdentity? Identity => null;
        public GpuMemoryProfile MemoryProfile => default;
        public GpuMemoryReading MemoryReading => GpuMemoryReading.Absent;
        public void RefreshMemoryReading() { }
        // An empty retirement, which the loss drains; every other service refuses.
        public GpuDeviceServices Services { get; } = new RefusingGpuDevice().Services;

        public bool RemoveDevice() {
            log.Add(item: "remove");

            return true;
        }
        public void WaitIdle() { }
    }
    // A host context that publishes no device.
    private sealed class NoDeviceHostContext : IHostContext {
        public bool HoldsCapability<TCapability>(out TCapability capability) where TCapability : class {
            capability = null!;

            return false;
        }
        public bool TryResolveCapability<TCapability>(out TCapability capability) where TCapability : class {
            capability = null!;

            return false;
        }
    }
}
