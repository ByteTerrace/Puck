using System.Numerics;
using Puck.Abstractions.Presentation;
using Puck.Commands;
using Puck.Input;
using Puck.World.Client;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Only the test world's own bindings may turn pad reports into a seat cursor, a contact and a drag.
/// Exercise the composed bindings, tick snapshots and production handlers with no mouse present.</summary>
public sealed class BoundPointerLawTests {
    private static readonly InputDeviceId Pad = InputDeviceId.FromKey(key: "gamepad:pointer");

    private static WorldBindingOverlay Overlay() => new(
        Document: new BindingProfileDocument(
            Chords: [new BindingChordDefinition(
                Group: "fixture",
                Page: new BindingPageDefinition(
                    Id: "fixture",
                    Entries: [
                        new BindingPageEntryDefinition(Command: "player.pointer.move", Sources: [InputSources.Gamepad.LeftStick]),
                        new BindingPageEntryDefinition(Command: "player.pointer.press", Sources: [InputSources.Gamepad.ButtonNorth]),
                        new BindingPageEntryDefinition(Command: PlayerCommandNames.OrbitCommand, Sources: [InputSources.Gamepad.ButtonEast]),
                    ]
                )
            )],
            Modifiers: [],
            Version: BindingProfileDocument.CurrentVersion
        ),
        Id: "fixture"
    );

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void OnlyAnAuthoredCursorCanPointPressAndDrag(bool bound) {
        const int Slot = 0;
        var definition = Fixtures.BuildDocument() with { BindingOverlaysRaw = (bound ? [Overlay()] : []) };
        using var fixture = Fixtures.FreshServer(definition: definition);
        var bindings = new WorldSeatBindings(definition: definition);
        var roster = new PlayerRoster(
            definition: definition,
            link: new LoopbackTransport(server: fixture.Server),
            profiles: fixture.Server.CaptureRosterProfiles(),
            seatBindings: bindings
        );
        var routes = new WorldSeatAuthorityRouter();
        var client = new WorldClient(composition: new WorldCompositionState(), definition: definition, roster: roster, seatRouter: routes);
        using var subscription = fixture.Server.AttachSink(sink: client);
        fixture.Step();
        roster.ObserveDeviceKind(device: Pad, kind: InputDeviceKind.Gamepad);
        _ = roster.AssignDevice(actingPrincipal: Principal.Console, device: Pad, targetSlot: Slot);
        var seat = Assert.IsType<SeatController>(@object: roster.Seat(slot: Slot));
        var pointer = new WorldPointer();
        var contacts = new WorldContacts();
        var views = new WorldSeatViewports();
        views.PublishClientExtent(height: 400, width: 800);
        views.Publish(
            camera: default,
            height: 800,
            region: new NormalizedRect(Height: 1, Width: 0.5f, X: 0.5f, Y: 0),
            slot: Slot,
            width: 1600
        );
        var input = new WorldSeatViewInput(client: client, contacts: contacts, pointer: pointer, roster: roster, seatRouter: routes, viewports: views);
        var registry = new CommandRegistry(modules: [new WorldPointerCommandModule(roster: roster, viewInput: input)]);
        // Check the live registry even when a boot in this process defers admission until its own registry exists.
        var errors = new List<string>();
        WorldAffordances.ValidateAgainst(
            channels: WorldChannelTable.For(definition: definition),
            commands: null,
            document: bindings.ComposedDocument(slot: Slot),
            errors: errors,
            registry: registry,
            seatModes: definition.SeatModes
        );
        Assert.Empty(collection: errors);
        foreach (var name in (string[])["player.pointer.move", "player.pointer.press"]) {
            Assert.Equal(expected: CommandBindability.Bindable, actual: WorldConsoleVerbCatalog.Lookup(name: name)?.Bindability);
            Assert.True(condition: registry.Submit(line: name).IsError);
        }
        using var router = new InputRouter(bindings: bindings, principalResolver: roster, registry: registry);
        var tick = 0UL;

        void Report(string source, CommandValue value, CommandPhase phase) {
            router.Capture(signal: new InputSignal(DeviceId: Pad, Phase: phase, Slot: Slot, Source: source, Value: value));
            registry.ApplySnapshot(snapshot: router.SnapshotForTick(tick: ++tick, windowEndTick: ulong.MaxValue));
        }

        var yaw = seat.View.Yaw;
        Report(phase: CommandPhase.Started, source: InputSources.Gamepad.ButtonNorth, value: CommandValue.Digital(active: true));
        if (bound) {
            Assert.Equal(expected: new Vector2(x: 600, y: 200), actual: Assert.Single(collection: contacts.Live(slot: Slot)).Position);
        }
        Report(phase: CommandPhase.Started, source: InputSources.Gamepad.ButtonEast, value: CommandValue.Digital(active: true));
        Report(phase: CommandPhase.Active, source: InputSources.Gamepad.LeftStick, value: CommandValue.Axis(value: Vector2.UnitX));
        if (!bound) {
            Assert.Null(@object: pointer.Positioned);
            Assert.Equal(expected: 0, actual: contacts.PendingCount);
            Assert.False(condition: input.IsSteering(slot: Slot));
            Assert.Equal(expected: yaw, actual: seat.View.Yaw);
            return;
        }

        Assert.True(condition: pointer.Position(slot: Slot).X > 600);
        Assert.Equal(expected: pointer.Position(slot: Slot), actual: Assert.Single(collection: contacts.Live(slot: Slot)).Position);
        Assert.NotEqual(expected: yaw, actual: seat.View.Yaw);
        Assert.False(condition: pointer.HasPosition(slot: 1));
        router.ReleaseHeld(device: Pad);
        registry.ApplySnapshot(snapshot: router.SnapshotForTick(tick: ++tick, windowEndTick: ulong.MaxValue));
        Assert.False(condition: pointer.IsAnyButtonDown(slot: Slot));
        Assert.Empty(collection: contacts.Live(slot: Slot));
        Assert.False(condition: input.IsSteering(slot: Slot));
    }
}
