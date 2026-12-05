using Xunit;

namespace Puck.Commands.Tests;

public sealed class PagedInputBindingsTests {
    private const string ActionCommand = "test.action";
    private const string ChannelCommand = "test.channel";
    private const string EditorCommand = "test.editor";
    private const string LongChordCommand = "test.chord.long";
    private const string ShortChordCommand = "test.chord.short";

    private static CompiledBindingProfile AnalogChordProfile() {
        return BindingProfile.Compile(
            channelCommandName: static _ => ChannelCommand,
            document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion,
                Modifiers: [new BindingModifierDefinition(
                        Id: "lt",
                        Sources: ["pad.leftTrigger"]
                    )],
                Chords: [
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "play.base",
                            Entries: [new BindingPageEntryDefinition(
                                    Sources: ["pad.leftTrigger"],
                                    Channel: new ChannelRef.Name(Value: "aim")
                                )]
                        )
                    ),
                    new BindingChordDefinition(
                        Group: "play",
                        Held: ["lt"],
                        Command: new BindingCommandDefinition(Command: ActionCommand)
                    ),
                    new BindingChordDefinition(
                        Group: "menu",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "menu.base",
                            Entries: [new BindingPageEntryDefinition(
                                    Sources: ["pad.leftTrigger"],
                                    Channel: new ChannelRef.Name(Value: "scroll")
                                )]
                        )
                    ),
                ]
            )
        );
    }
    private static PagedInputBindings Bindings(IReadOnlyList<BindingPageEntryDefinition> entries) {
        return new PagedInputBindings(profile: Profile(entries: entries));
    }
    private static CompiledBindingProfile GroupProfile() {
        return BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [
                new BindingModifierDefinition(
                    Id: "left",
                    Sources: ["key.left"]
                ),
                new BindingModifierDefinition(
                    Id: "right",
                    Sources: ["key.right"]
                ),
            ],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: [
                        new BindingPageEntryDefinition(
                                Sources: ["key.left"],
                                Command: ActionCommand
                            ),
                        new BindingPageEntryDefinition(
                                Sources: ["key.right"],
                                Command: ActionCommand
                            ),
                    ]
                    )
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Chord: ["left", "right"],
                    Command: new BindingCommandDefinition(
                        Command: LongChordCommand,
                        HoldRelease: true
                    )
                ),
                new BindingChordDefinition(
                    Group: "editor",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "edit",
                        Entries: [
                        new BindingPageEntryDefinition(
                                Sources: ["key.left"],
                                Command: EditorCommand
                            ),
                        new BindingPageEntryDefinition(
                                Sources: ["key.right"],
                                Command: EditorCommand
                            ),
                    ]
                    )
                ),
                new BindingChordDefinition(
                    Group: "editor",
                    Chord: ["left"],
                    Page: new BindingPageDefinition(
                        Id: "edit-left",
                        Entries: []
                    )
                ),
            ]
        ));
    }
    private static CompiledBindingProfile OverlappingChordProfile() {
        return BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [
                new BindingModifierDefinition(
                    Id: "left",
                    Sources: ["key.left"]
                ),
                new BindingModifierDefinition(
                    Id: "right",
                    Sources: ["key.right"]
                ),
            ],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: [new BindingPageEntryDefinition(
                                Sources: ["key.left"],
                                Command: ActionCommand
                            )]
                    )
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Chord: ["right"],
                    Command: new BindingCommandDefinition(Command: ShortChordCommand)
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Chord: ["left", "right"],
                    Command: new BindingCommandDefinition(
                        Command: LongChordCommand,
                        HoldRelease: true
                    )
                ),
            ]
        ));
    }
    private static CompiledBindingProfile Profile(IReadOnlyList<BindingPageEntryDefinition> entries, string pageId = "base") {
        return BindingProfile.Compile(
            document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion,
                Modifiers: [],
                Chords: [new BindingChordDefinition(
                        Group: "play",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: pageId,
                            Entries: entries
                        )
                    )]
            ),
            channelCommandName: static _ => ChannelCommand
        );
    }
    private static InputSignal Reassert(string source) {
        return new InputSignal(
            Source: source,
            DeviceId: default,
            Value: CommandValue.Digital(active: true),
            Phase: CommandPhase.Active
        );
    }
    private static void Resolve(PagedInputBindings bindings, InputSignal signal, bool pressesWithheld = false) {
        _ = bindings.Resolve(
            pressesWithheld: pressesWithheld,
            signal: in signal,
            slot: 0
        );
    }
    private static BindingPageDefinition Ring(string id) {
        return new BindingPageDefinition(
            Id: id,
            Entries: [
            new BindingPageEntryDefinition(
                    Sources: null,
                    Command: ActionCommand
                ),
            new BindingPageEntryDefinition(
                    Sources: null,
                    Command: ActionCommand
                ),
        ]
        );
    }
    private static InputRouter Router(PagedInputBindings bindings, params (string Name, CommandValueKind Kind)[] definitions) {
        return Router(
            bindings: bindings,
            registry: out _,
            definitions: definitions
        );
    }
    private static InputRouter Router(PagedInputBindings bindings, out CommandRegistry registry, params (string Name, CommandValueKind Kind)[] definitions) {
        registry = new CommandRegistry(modules: [new TestModule(definitions: definitions)]);

        return new InputRouter(
            registry: registry,
            bindings: bindings,
            principalResolver: new ConsolePrincipal()
        );
    }
    private static InputSignal Trigger(float value) => new(
        Source: "pad.leftTrigger",
        DeviceId: default,
        Value: CommandValue.Axis(value: value),
        Phase: CommandPhase.Active
    );
    private static CompiledBindingProfile WheelProfile(string wheelId) {
        return BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [],
            Chords: [new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "hold",
                        Entries: []
                    )
                )],
            Wheels: [new BindingWheelDefinition(
                    Id: wheelId,
                    Group: "play",
                    HoldPages: ["hold"],
                    Rings: [Ring(id: "inner")]
                )]
        ));
    }

    [Fact]
    public void AChordCompletingPressIsStillJudgedByTheActivePagesTappedActivator() {
        var bindings = new PagedInputBindings(profile: BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: [new BindingPageEntryDefinition(
                                Sources: null,
                                Command: ActionCommand,
                                Activator: new BindingActivatorDefinition(
                                    Sequence: ["key.a", "key.b"],
                                    Mode: BindingActivatorMode.Tapped
                                )
                            )]
                    )
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Chord: ["key.x"],
                    Command: new BindingCommandDefinition(Command: ShortChordCommand)
                ),
            ]
        )));

        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.a"),
            slot: 0
        );
        // The chord row owns this press — and the half-finished tap must still see it as the wrong input it is.
        Assert.Null(@object: bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.x"),
            slot: 0
        ));
        _ = bindings.DrainChordEdges(slot: 0);
        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.b"),
            slot: 0
        );

        Assert.DoesNotContain(
            collection: bindings.DrainChordEdges(slot: 0).ToArray(),
            filter: static edge => (edge.Command == ActionCommand)
        );
    }
    [Fact]
    public void AGroupFlipAbandonsTheOutgoingPagesActivatorProgress() {
        var bindings = new PagedInputBindings(profile: BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: [new BindingPageEntryDefinition(
                                Sources: null,
                                Command: ActionCommand,
                                Activator: new BindingActivatorDefinition(
                                    Sequence: ["key.a", "key.b"],
                                    Mode: BindingActivatorMode.Tapped
                                )
                            )]
                    )
                ),
                new BindingChordDefinition(
                    Group: "editor",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "edit",
                        Entries: []
                    )
                ),
            ]
        )));

        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.a"),
            slot: 0
        );
        Assert.True(condition: bindings.SetActiveGroup(
            group: "editor",
            slot: 0
        ));
        Assert.True(condition: bindings.SetActiveGroup(
            group: "play",
            slot: 0
        ));
        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.b"),
            slot: 0
        );

        Assert.Empty(collection: bindings.DrainChordEdges(slot: 0).ToArray());
    }
    [Fact]
    public void AGroupFlipKeepsBoundArmedChordAndDisarmsUnboundOne() {
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [
                new BindingModifierDefinition(Id: "left", Sources: ["key.left"]),
                new BindingModifierDefinition(Id: "right", Sources: ["key.right"]),
            ],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(Id: "base", Entries: [])
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Chord: ["left", "right"],
                    Command: new BindingCommandDefinition(Command: LongChordCommand, HoldRelease: true)
                ),
                // Inherited chord survives into pointer; editor binds key.left/key.right so it takes the chord over.
                new BindingChordDefinition(
                    Group: "pointer",
                    Chord: [],
                    Page: new BindingPageDefinition(Id: "pointer", Inherits: "base", Entries: [])
                ),
                new BindingChordDefinition(
                    Group: "editor",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "edit",
                        Entries: [
                            new BindingPageEntryDefinition(Sources: ["key.left"], Command: EditorCommand),
                            new BindingPageEntryDefinition(Sources: ["key.right"], Command: EditorCommand),
                        ]
                    )
                ),
            ]
        ));
        var kept = new PagedInputBindings(profile: profile);

        _ = kept.Resolve(pressesWithheld: false, signal: InputSignal.Press(source: "key.left"), slot: 0);
        _ = kept.Resolve(pressesWithheld: false, signal: InputSignal.Press(source: "key.right"), slot: 0);
        _ = kept.DrainChordEdges(slot: 0);
        Assert.True(condition: kept.SetActiveGroup(group: "pointer", slot: 0));
        Assert.Null(@object: kept.Resolve(pressesWithheld: false, signal: InputSignal.Release(source: "key.right"), slot: 0));

        var release = Assert.Single(collection: kept.DrainChordEdges(slot: 0).ToArray());

        Assert.Equal(expected: LongChordCommand, actual: release.Command);
        Assert.Equal(expected: CommandPhase.Completed, actual: release.Phase);

        var dropped = new PagedInputBindings(profile: profile);

        _ = dropped.Resolve(pressesWithheld: false, signal: InputSignal.Press(source: "key.left"), slot: 0);
        _ = dropped.Resolve(pressesWithheld: false, signal: InputSignal.Press(source: "key.right"), slot: 0);
        _ = dropped.DrainChordEdges(slot: 0);
        Assert.True(condition: dropped.SetActiveGroup(group: "editor", slot: 0));
        Assert.Null(@object: dropped.Resolve(pressesWithheld: false, signal: InputSignal.Release(source: "key.right"), slot: 0));
        Assert.Empty(collection: dropped.DrainChordEdges(slot: 0).ToArray());
    }
    [Fact]
    public void AGroupFlipKeepsTheChordTrackerAndOnlyStillBoundLatches() {
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [new BindingModifierDefinition(Id: "left", Sources: ["key.left"])],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: [
                            new BindingPageEntryDefinition(Sources: ["key.left"], Command: ActionCommand),
                            new BindingPageEntryDefinition(Sources: ["key.shared"], Command: ShortChordCommand),
                        ]
                    )
                ),
                new BindingChordDefinition(
                    Group: "editor",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "edit",
                        Entries: [
                            new BindingPageEntryDefinition(Sources: ["key.left"], Command: EditorCommand),
                            new BindingPageEntryDefinition(Sources: ["key.right"], Command: EditorCommand),
                            new BindingPageEntryDefinition(Sources: ["key.shared"], Command: ShortChordCommand),
                        ]
                    )
                ),
                new BindingChordDefinition(
                    Group: "editor",
                    Chord: ["left"],
                    Page: new BindingPageDefinition(Id: "edit-left", Entries: [])
                ),
            ]
        ));
        var bindings = new PagedInputBindings(profile: profile);

        _ = bindings.Resolve(pressesWithheld: false, signal: InputSignal.Press(source: "key.left"), slot: 0);
        _ = bindings.Resolve(pressesWithheld: false, signal: InputSignal.Press(source: "key.shared"), slot: 0);
        Assert.True(condition: bindings.SetActiveGroup(group: "editor", slot: 0));

        // The tracker survived: the new group re-resolves against the SAME held modifiers.
        Assert.Equal(expected: "edit-left", actual: bindings.ViewFor(slot: 0).PageId);
        // The still-bound latch survived even while a held modifier selects an empty sub-page.
        Assert.Equal(
            expected: ShortChordCommand,
            actual: Assert.Single(collection: bindings.Resolve(pressesWithheld: false, signal: InputSignal.Release(source: "key.shared"), slot: 0)!).Command
        );
        // The unbound latch (key.left -> ActionCommand) was pruned, so releasing key.left leaves edit-left and resolves
        // against editor's resting page instead of returning the retired ActionCommand.
        Assert.Equal(
            expected: EditorCommand,
            actual: Assert.Single(collection: bindings.Resolve(pressesWithheld: false, signal: InputSignal.Release(source: "key.left"), slot: 0)!).Command
        );
        // A new press uses the new group's page.
        Assert.Equal(
            expected: EditorCommand,
            actual: Assert.Single(collection: bindings.Resolve(pressesWithheld: false, signal: InputSignal.Press(source: "key.right"), slot: 0)!).Command
        );
    }
    [Fact]
    public void AContextSwitchThroughInputRouterKeepsStillBoundHoldsAndTogglesAndCancelsUnboundOnes() {
        const string RunChannel = "channel.run";
        const string JumpChannel = "channel.jump";
        const string OrbitCommand = "player.orbit";
        const string TapChannel = "channel.tap";
        const string MoveCommand = "player.move";

        var profile = BindingProfile.Compile(
            channelCommandName: static channel => $"channel.{((ChannelRef.Name)channel).Value}",
            document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion,
                Modifiers: [],
                Chords: [
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "base",
                            Entries: [
                                new BindingPageEntryDefinition(Sources: ["keyboard.shiftLeft"], Channel: new ChannelRef.Name(Value: "run"), Scale: 1f),
                                new BindingPageEntryDefinition(Sources: ["gamepad.leftStickPress"], Channel: new ChannelRef.Name(Value: "run"), Mode: BindingEntryMode.Toggle, Scale: 1f),
                                new BindingPageEntryDefinition(Sources: ["gamepad.buttonSouth"], Channel: new ChannelRef.Name(Value: "jump"), Scale: 1f),
                                new BindingPageEntryDefinition(Sources: ["gamepad.leftStick"], Command: MoveCommand),
                                new BindingPageEntryDefinition(Sources: ["mouse.button1"], Command: OrbitCommand),
                            ]
                        )
                    ),
                    new BindingChordDefinition(
                        Group: "pointer",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "pointer",
                            Inherits: "base",
                            Entries: [
                                new BindingPageEntryDefinition(Sources: ["mouse.button1"], Channel: new ChannelRef.Name(Value: "tap"), Scale: 1f),
                            ]
                        )
                    ),
                    new BindingChordDefinition(
                        Group: "tabletop",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "board",
                            Entries: [
                                new BindingPageEntryDefinition(Sources: ["gamepad.leftStick"], Command: MoveCommand),
                            ]
                        )
                    ),
                ]
            )
        );
        var bindings = new PagedInputBindings(profile: profile);
        using var router = Router(
            bindings: bindings,
            definitions: [
                (RunChannel, CommandValueKind.Axis1D),
                (JumpChannel, CommandValueKind.Axis1D),
                (TapChannel, CommandValueKind.Axis1D),
                (MoveCommand, CommandValueKind.Axis2D),
                (OrbitCommand, CommandValueKind.Digital),
            ]
        );

        // Toggle run on gamepad, hold shiftLeft run, hold leftStick movement, and hold mouse.button1 orbit.
        router.Capture(signal: InputSignal.Press(source: "gamepad.leftStickPress"));
        router.Capture(signal: InputSignal.Release(source: "gamepad.leftStickPress"));
        router.Capture(signal: InputSignal.Press(source: "keyboard.shiftLeft"));
        router.Capture(signal: new InputSignal(
            DeviceId: default,
            Source: "gamepad.leftStick",
            Value: CommandValue.Axis(value: new System.Numerics.Vector2(x: 0f, y: 1f)),
            Phase: CommandPhase.Active
        ));
        router.Capture(signal: InputSignal.Press(source: "mouse.button1"));
        _ = router.SnapshotForTick(tick: 1UL, windowEndTick: ulong.MaxValue);

        Assert.True(condition: router.IsCommandHeld(slot: 0, command: RunChannel));
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: MoveCommand));
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: OrbitCommand));

        // Flip to pointer: run (both toggle and shiftLeft) and move survive; orbit is unbound and cancels.
        Assert.True(condition: bindings.SetActiveGroup(group: "pointer", slot: 0));
        var pointerTick = router.SnapshotForTick(tick: 2UL, windowEndTick: ulong.MaxValue);
        var pointerEntries = Assert.Single(collection: pointerTick.Lanes).Entries.ToArray();

        Assert.True(condition: router.IsCommandHeld(slot: 0, command: RunChannel));
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: MoveCommand));
        Assert.False(condition: router.IsCommandHeld(slot: 0, command: OrbitCommand));
        Assert.Contains(collection: pointerEntries, filter: entry => ((entry.Phase == CommandPhase.Canceled) && (entry.Source == "mouse.button1")));
        Assert.DoesNotContain(collection: pointerEntries, filter: entry => ((entry.Phase == CommandPhase.Canceled) && ((entry.Source == "keyboard.shiftLeft") || (entry.Source == "$toggle:channel.run"))));

        // Releasing shiftLeft drops only shiftLeft's contribution; the gamepad run toggle still holds run.
        router.Capture(signal: InputSignal.Release(source: "keyboard.shiftLeft"));
        _ = router.SnapshotForTick(tick: 3UL, windowEndTick: ulong.MaxValue);
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: RunChannel));

        // Returning to play keeps the gamepad run toggle active.
        Assert.True(condition: bindings.SetActiveGroup(group: "play", slot: 0));
        _ = router.SnapshotForTick(tick: 4UL, windowEndTick: ulong.MaxValue);
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: RunChannel));

        // Switching to tabletop (which binds move but not run) cancels the run toggle and keeps move.
        Assert.True(condition: bindings.SetActiveGroup(group: "tabletop", slot: 0));
        var tabletopTick = router.SnapshotForTick(tick: 5UL, windowEndTick: ulong.MaxValue);
        var tabletopEntries = Assert.Single(collection: tabletopTick.Lanes).Entries.ToArray();

        Assert.False(condition: router.IsCommandHeld(slot: 0, command: RunChannel));
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: MoveCommand));
        Assert.Contains(collection: tabletopEntries, filter: entry => ((entry.Phase == CommandPhase.Canceled) && (entry.Source == "$toggle:channel.run")));

        // Returning to play and pressing leftStickPress turns run back ON (its latch was cleared when tabletop cancelled it).
        Assert.True(condition: bindings.SetActiveGroup(group: "play", slot: 0));
        router.Capture(signal: InputSignal.Press(source: "gamepad.leftStickPress"));
        _ = router.SnapshotForTick(tick: 6UL, windowEndTick: ulong.MaxValue);
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: RunChannel));
    }
    [Fact]
    public void AContextSwitchSplitsAMultiBindingSourceAndIsolatesOtherSlots() {
        const string RiseChannel = "channel.rise";
        const string JumpChannel = "channel.jump";

        var profile = BindingProfile.Compile(
            channelCommandName: static channel => $"channel.{((ChannelRef.Name)channel).Value}",
            document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion,
                Modifiers: [],
                Chords: [
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "base",
                            Entries: [
                                new BindingPageEntryDefinition(Sources: ["gamepad.buttonSouth"], Channel: new ChannelRef.Name(Value: "rise"), Scale: 1f),
                                new BindingPageEntryDefinition(Sources: ["gamepad.buttonSouth"], Channel: new ChannelRef.Name(Value: "jump"), Scale: 1f),
                            ]
                        )
                    ),
                    new BindingChordDefinition(
                        Group: "hover",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "hover",
                            Entries: [
                                new BindingPageEntryDefinition(Sources: ["gamepad.buttonSouth"], Channel: new ChannelRef.Name(Value: "rise"), Scale: 1f),
                            ]
                        )
                    ),
                ]
            )
        );
        var bindings = new PagedInputBindings(profile: profile);
        using var router = Router(
            bindings: bindings,
            definitions: [
                (RiseChannel, CommandValueKind.Axis1D),
                (JumpChannel, CommandValueKind.Axis1D),
            ]
        );

        router.Capture(signal: InputSignal.Press(deviceId: InputDeviceId.FromKey(key: "pad:1"), source: "gamepad.buttonSouth") with { Slot = 0 });
        router.Capture(signal: InputSignal.Press(deviceId: InputDeviceId.FromKey(key: "pad:2"), source: "gamepad.buttonSouth") with { Slot = 1 });
        _ = router.SnapshotForTick(tick: 1UL, windowEndTick: ulong.MaxValue);

        Assert.True(condition: bindings.SetActiveGroup(group: "hover", slot: 0));
        _ = router.SnapshotForTick(tick: 2UL, windowEndTick: ulong.MaxValue);

        // Slot 0 keeps rise and drops jump; slot 1 is untouched.
        Assert.True(condition: router.IsCommandHeld(slot: 0, command: RiseChannel));
        Assert.False(condition: router.IsCommandHeld(slot: 0, command: JumpChannel));
        Assert.True(condition: router.IsCommandHeld(slot: 1, command: RiseChannel));
        Assert.True(condition: router.IsCommandHeld(slot: 1, command: JumpChannel));

        // Releasing buttonSouth on slot 0 releases only rise (never emits a duplicate release for jump).
        router.Capture(signal: InputSignal.Release(deviceId: InputDeviceId.FromKey(key: "pad:1"), source: "gamepad.buttonSouth") with { Slot = 0 });
        var releaseTick = router.SnapshotForTick(tick: 3UL, windowEndTick: ulong.MaxValue);
        var slot0Entries = Assert.Single(collection: releaseTick.Lanes.ToArray(), predicate: static lane => (lane.Slot == 0)).Entries.ToArray();

        Assert.False(condition: router.IsCommandHeld(slot: 0, command: RiseChannel));
        Assert.Contains(collection: slot0Entries, filter: entry => ((entry.Phase == CommandPhase.Completed) && (entry.Source == "gamepad.buttonSouth")));
        Assert.Equal(expected: 1, actual: slot0Entries.Count(predicate: static entry => (entry.Phase == CommandPhase.Completed)));
    }
    [Fact]
    public void AModifierReleaseThatSatisfiesAShorterRowKeepsItsOwnAuthoredBinding() {
        var bindings = new PagedInputBindings(profile: OverlappingChordProfile());

        Assert.Equal(
            actual: Assert.Single(collection: bindings.Resolve(
                pressesWithheld: false,
                signal: InputSignal.Press(source: "key.left"),
                slot: 0
            )!).Command,
            expected: ActionCommand
        );
        Assert.Null(@object: bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.right"),
            slot: 0
        ));

        // Releasing key.left breaks [left, right] AND leaves [right] exactly satisfied, so a command row fires on
        // this signal — but key.left is not a member of the row that fired, so the chord does not own the release.
        Assert.Equal(
            actual: Assert.Single(collection: bindings.Resolve(
                pressesWithheld: false,
                signal: InputSignal.Release(source: "key.left"),
                slot: 0
            )!).Command,
            expected: ActionCommand
        );
        // The latch cleared with that release, so the next press resolves rather than being swallowed.
        Assert.Equal(
            actual: Assert.Single(collection: bindings.Resolve(
                pressesWithheld: false,
                signal: InputSignal.Press(source: "key.left"),
                slot: 0
            )!).Command,
            expected: ActionCommand
        );
    }
    [Fact]
    public void AModifierReleaseThatSatisfiesAShorterRowStillFiresThatRowsPressEdge() {
        var bindings = new PagedInputBindings(profile: OverlappingChordProfile());

        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.left"),
            slot: 0
        );
        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.right"),
            slot: 0
        );
        _ = bindings.DrainChordEdges(slot: 0);
        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Release(source: "key.left"),
            slot: 0
        );

        var edges = bindings.DrainChordEdges(slot: 0).ToArray();

        Assert.Contains(
            collection: edges,
            filter: static edge => ((edge.Command == LongChordCommand) && (edge.Phase == CommandPhase.Completed))
        );
        Assert.Contains(
            collection: edges,
            filter: static edge => ((edge.Command == ShortChordCommand) && (edge.Phase == CommandPhase.Started))
        );
    }
    [Fact]
    public void AWithheldCompletionArmsNothingAndEmitsOnlyTheBreak() {
        var bindings = new PagedInputBindings(profile: OverlappingChordProfile());

        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.left")
        );
        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.right")
        );
        _ = bindings.DrainChordEdges(slot: 0);

        // The router will discard every press this resolve produces, so the shorter row that key.left's release
        // leaves exactly satisfied must be neither started nor ARMED — only the deeper row's break is owed.
        Resolve(
            bindings: bindings,
            pressesWithheld: true,
            signal: InputSignal.Release(source: "key.left")
        );

        var withheld = bindings.DrainChordEdges(slot: 0).ToArray();
        var broke = Assert.Single(collection: withheld);

        Assert.Equal(
            actual: broke.Command,
            expected: LongChordCommand
        );
        Assert.Equal(
            actual: broke.Phase,
            expected: CommandPhase.Completed
        );

        // An unarmed row owes nothing: releasing its remaining member emits no completion for a command that never
        // started.
        Resolve(
            bindings: bindings,
            signal: InputSignal.Release(source: "key.right")
        );
        Assert.Empty(collection: bindings.DrainChordEdges(slot: 0).ToArray());

        // And the row is not stuck: a later real press completes it exactly as it always did.
        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.right")
        );

        var pressed = Assert.Single(collection: bindings.DrainChordEdges(slot: 0).ToArray());

        Assert.Equal(
            actual: pressed.Command,
            expected: ShortChordCommand
        );
        Assert.Equal(
            actual: pressed.Phase,
            expected: CommandPhase.Started
        );
    }
    [Fact]
    public void AnAnalogChordSourcesPageBindingResolvesAgainAfterItReturnsToRest() {
        var bindings = new PagedInputBindings(profile: AnalogChordProfile());

        Resolve(
            bindings: bindings,
            signal: Trigger(value: 0.9f)
        );
        Resolve(
            bindings: bindings,
            signal: Trigger(value: 0f)
        );

        // The group carrying the chord row is no longer active, and the trigger's own claim ended when it centred,
        // so the menu page's entry for it is what the next deflection resolves to.
        Assert.True(condition: bindings.SetActiveGroup(
            group: "menu",
            slot: 0
        ));

        var deflected = Trigger(value: 0.9f);

        Assert.NotNull(@object: bindings.Resolve(
            pressesWithheld: false,
            signal: in deflected,
            slot: 0
        ));
    }
    [Fact]
    public void AuthoredTextReachesAnActivatorPressButNotItsCarriedStateOrRelease() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: null,
                Command: ActionCommand,
                Text: "first second",
                Activator: new BindingActivatorDefinition(Sequence: ["key.a", "key.b"])
            )]);
        var router = Router(
            bindings: bindings,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        router.Capture(signal: InputSignal.Press(source: "key.a"));
        _ = router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        );
        router.Capture(signal: InputSignal.Press(source: "key.b"));
        var opened = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.True(condition: opened.Dispatch);
        Assert.Equal(
            expected: $"{ActionCommand} first second",
            actual: opened.Text
        );

        var carried = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 3UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.False(condition: carried.Dispatch);
        Assert.Null(@object: carried.Text);

        router.Capture(signal: InputSignal.Release(source: "key.a"));
        var closed = Assert.Single(
            Assert.Single(collection: router.SnapshotForTick(
                tick: 4UL,
                windowEndTick: ulong.MaxValue
            ).Lanes).Entries,
            predicate: static entry => (entry.Phase == CommandPhase.Completed)
        );

        Assert.Null(@object: closed.Text);
    }
    [Fact]
    public void ChannelCommandChordRecoversAsActiveWhileAnEdgeCommandChordDoesNot() {
        static PagedInputBindings ChordBindings(BindingCommandDefinition command) => new(profile: BindingProfile.Compile(
            document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion,
                Modifiers: [new BindingModifierDefinition(
                        Id: "hold",
                        Sources: ["key.hold"]
                    )],
                Chords: [
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "base",
                            Entries: []
                        )
                    ),
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: ["hold"],
                        Command: command
                    ),
                ]
            ),
            channelCommandName: static _ => ChannelCommand
        ));

        var actionBindings = ChordBindings(command: new BindingCommandDefinition(Command: ActionCommand));
        var actionRouter = Router(
            bindings: actionBindings,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        actionRouter.Capture(signal: InputSignal.Reassert(source: "key.hold"));
        Assert.Empty(collection: actionRouter.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);

        var channelBindings = ChordBindings(command: new BindingCommandDefinition(Channel: new ChannelRef.Name(Value: "movement")));
        var channelRouter = Router(
            bindings: channelBindings,
            definitions: [(ChannelCommand, CommandValueKind.Axis1D)]
        );

        channelRouter.Capture(signal: InputSignal.Reassert(source: "key.hold"));
        var recovered = Assert.Single(collection: Assert.Single(collection: channelRouter.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Active,
            actual: recovered.Phase
        );
        Assert.True(condition: recovered.Dispatch);
        Assert.True(condition: channelRouter.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));
    }
    [Fact]
    public void CompiledProfileDefensivelyOwnsAuthoredCollections() {
        var modifiers = new List<BindingModifierDefinition> {
            new(
            Id: "shift",
            Sources: ["key.shift"]
        ),
        };
        var sequence = new List<string> { "key.a", "key.b", };
        var sources = new List<string> { "key.action", };
        var entries = new List<BindingPageEntryDefinition> {
            new(
            Sources: sources,
            Command: ActionCommand
        ),
            new(
            Sources: null,
            Command: ActionCommand,
            Activator: new BindingActivatorDefinition(Sequence: sequence)
        ),
        };
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: modifiers,
            Chords: [new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: entries
                    )
                )]
        ));

        modifiers.Clear();
        entries.Clear();
        sequence.Clear();
        sources.Clear();

        var bindings = new PagedInputBindings(profile: profile);
        var resolved = bindings.Resolve(
            slot: 0,
            source: "key.action"
        );

        Assert.Single(collection: profile.Modifiers);
        Assert.Single(collection: resolved!);
        Assert.Equal(
            expected: 2,
            actual: bindings.ViewFor(slot: 0).Buttons.Count
        );
        Assert.Equal(
            expected: ["key.action"],
            actual: bindings.ViewFor(slot: 0).Buttons[0].Sources
        );

        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.a")
        );
        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.b")
        );
        Assert.Single(collection: bindings.DrainChordEdges(slot: 0).ToArray());
    }
    [Fact]
    public void CompiledWheelDefensivelyOwnsNestedThresholdCollections() {
        var thresholds = new List<float> { 0.5f, };
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [],
            Chords: [new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "hold",
                        Entries: []
                    )
                )],
            Wheels: [new BindingWheelDefinition(
                    Id: "tools",
                    Group: "play",
                    HoldPages: ["hold"],
                    Rings: [
                    Ring(id: "inner"),
                    Ring(id: "outer"),
                ],
                    Style: new BindingWheelStyleDefinition(
                        RingSelection: BindingWheelRingSelectionMode.Excursion,
                        Excursion: new BindingWheelExcursionDefinition(
                            DeadZone: 0.1f,
                            Thresholds: thresholds
                        )
                    )
                )]
        ));

        thresholds[0] = 0.9f;

        var wheel = new PagedInputBindings(profile: profile).WheelFor(slot: 0)!;

        Assert.Equal(
            expected: 0.5f,
            actual: Assert.Single(collection: wheel.Style.Excursion!.Thresholds)
        );
        Assert.Equal(
            expected: 0.25f,
            actual: Assert.Single(collection: wheel.Excursion!.ThresholdsSquared)
        );
    }
    [Fact]
    public void DigitalReassertionRecoversAChannelWithoutFiringCommandsOrActivators() {
        var bindings = Bindings(entries: [
            new BindingPageEntryDefinition(
                Sources: ["key.edge"],
                Command: ActionCommand
            ),
            new BindingPageEntryDefinition(
                Sources: ["key.drive"],
                Channel: new ChannelRef.Name(Value: "movement")
            ),
            new BindingPageEntryDefinition(
                Sources: null,
                Command: ActionCommand,
                Activator: new BindingActivatorDefinition(Sequence: ["key.a", "key.b"])
            ),
        ]);
        var router = Router(
            bindings: bindings,
            registry: out var registry,
            definitions: [
                (ActionCommand, CommandValueKind.Digital),
                (ChannelCommand, CommandValueKind.Axis1D),
            ]
        );

        router.Capture(signal: InputSignal.Reassert(source: "key.edge"));
        router.Capture(signal: InputSignal.Reassert(source: "key.a"));
        router.Capture(signal: InputSignal.Reassert(source: "key.b"));
        Assert.Empty(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);

        router.Capture(signal: InputSignal.Reassert(source: "key.drive"));
        var recovered = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.True(condition: registry.TryGetId(
            id: out var channelId,
            name: ChannelCommand
        ));
        Assert.Equal(
            expected: channelId,
            actual: recovered.CommandId
        );
        Assert.Equal(
            expected: CommandPhase.Active,
            actual: recovered.Phase
        );
        Assert.True(condition: recovered.Dispatch);
        Assert.Equal(
            expected: 1f,
            actual: recovered.Value.AsAxis1D
        );
        Assert.True(condition: router.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));

        router.Capture(signal: InputSignal.Release(source: "key.drive"));
        var released = Assert.Single(
            Assert.Single(collection: router.SnapshotForTick(
                tick: 3UL,
                windowEndTick: ulong.MaxValue
            ).Lanes).Entries,
            predicate: static entry => (entry.Phase == CommandPhase.Completed)
        );

        Assert.True(condition: released.Dispatch);
        Assert.False(condition: router.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));
    }
    [Fact]
    public void HeldActivatorOpensInOrderAndClosesWhenAMemberReleases() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: null,
                Command: ActionCommand,
                Activator: new BindingActivatorDefinition(Sequence: ["key.a", "key.b"])
            )]);
        var router = Router(
            bindings: bindings,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        router.Capture(signal: InputSignal.Press(source: "key.a"));
        Assert.Empty(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);

        router.Capture(signal: InputSignal.Press(source: "key.b"));
        var opened = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Started,
            actual: opened.Phase
        );
        Assert.True(condition: router.IsCommandHeld(
            command: ActionCommand,
            slot: 0
        ));

        router.Capture(signal: InputSignal.Release(source: "key.a"));
        var closed = Assert.Single(
            Assert.Single(collection: router.SnapshotForTick(
                tick: 3UL,
                windowEndTick: ulong.MaxValue
            ).Lanes).Entries,
            predicate: static entry => (entry.Phase == CommandPhase.Completed)
        );

        Assert.False(condition: closed.Dispatch);
        Assert.False(condition: router.IsCommandHeld(
            command: ActionCommand,
            slot: 0
        ));
    }
    [Fact]
    public void HeldCommandAuthoredAsAPressRowAndAReleaseRowDispatchesItsRelease() {
        var profile = BindingProfile.Compile(
            document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion,
                Modifiers: [new BindingModifierDefinition(
                        Id: "lmb",
                        Sources: ["mouse.button1"]
                    )],
                Chords: [new BindingChordDefinition(
                        Group: "play",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "base",
                            Entries: [
                        new BindingPageEntryDefinition(
                                    Sources: ["mouse.button1"],
                                    Command: ActionCommand
                                ),
                        new BindingPageEntryDefinition(
                                    Sources: ["mouse.button1"],
                                    Command: ActionCommand,
                                    ActivateOn: CommandPhase.Completed
                                ),
                    ]
                        )
                    )]
            ),
            channelCommandName: static _ => ChannelCommand
        );
        var bindings = new PagedInputBindings(profile: profile);
        var router = Router(
            bindings: bindings,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        router.Capture(signal: InputSignal.Press(source: "mouse.button1"));
        var pressed = Assert.Single(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries;

        Assert.Contains(
            collection: pressed,
            filter: e => (e.Dispatch && (e.Phase == CommandPhase.Started))
        );

        router.Capture(signal: InputSignal.Release(source: "mouse.button1"));
        var lanes = router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes;

        Assert.NotEmpty(collection: lanes);
        Assert.Contains(
            collection: lanes[0].Entries,
            filter: e => (e.Dispatch && (e.Phase == CommandPhase.Completed))
        );
    }
    [Fact]
    public void HoldsSourceGoesFalseOnceAnAnalogChordSourceHasReturnedToRest() {
        var bindings = new PagedInputBindings(profile: AnalogChordProfile());

        Resolve(
            bindings: bindings,
            signal: Trigger(value: 0.9f)
        );

        Assert.True(condition: bindings.HoldsSource(
            slot: 0,
            source: "pad.leftTrigger"
        ));

        // A CONTINUOUS producer reports its release the only way it can — an Active-phase inactive sample. That is
        // the release everywhere else (BindingChordTracker.Apply, InputRouter.ApplySignal), so the chord's claim on
        // the source ends with it; otherwise the router's focus-exempt idle gate is answered "held" forever.
        Resolve(
            bindings: bindings,
            signal: Trigger(value: 0f)
        );

        Assert.False(condition: bindings.HoldsSource(
            slot: 0,
            source: "pad.leftTrigger"
        ));
    }
    [Fact]
    public void ModifierPageAndCommandChordTransitionsStayCoherent() {
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [
                new BindingModifierDefinition(
                    Id: "left",
                    Sources: ["key.left"]
                ),
                new BindingModifierDefinition(
                    Id: "right",
                    Sources: ["key.right"]
                ),
            ],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: []
                    )
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Chord: ["left"],
                    Page: new BindingPageDefinition(
                        Id: "left-page",
                        Entries: []
                    )
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Chord: ["left", "right"],
                    Command: new BindingCommandDefinition(
                        Command: ActionCommand,
                        HoldRelease: true
                    )
                ),
            ]
        ));
        var bindings = new PagedInputBindings(profile: profile);

        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.left")
        );
        Assert.Equal(
            expected: "left-page",
            actual: bindings.ViewFor(slot: 0).PageId
        );
        Assert.Empty(collection: bindings.DrainChordEdges(slot: 0).ToArray());

        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.right")
        );
        var press = Assert.Single(collection: bindings.DrainChordEdges(slot: 0).ToArray());

        Assert.Equal(
            expected: ActionCommand,
            actual: press.Command
        );
        Assert.Equal(
            expected: CommandPhase.Started,
            actual: press.Phase
        );
        Assert.Equal(
            expected: "left-page",
            actual: bindings.ViewFor(slot: 0).PageId
        );

        Resolve(
            bindings: bindings,
            signal: InputSignal.Release(source: "key.left")
        );
        var release = Assert.Single(collection: bindings.DrainChordEdges(slot: 0).ToArray());

        Assert.Equal(
            expected: ActionCommand,
            actual: release.Command
        );
        Assert.Equal(
            expected: CommandPhase.Completed,
            actual: release.Phase
        );
        Assert.True(condition: release.Dispatch);
        Assert.Equal(
            expected: "base",
            actual: bindings.ViewFor(slot: 0).PageId
        );
    }
    [Fact]
    public void ModifierTrackerReportsOnlyHeldOrderChanges() {
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [new BindingModifierDefinition(
                    Id: "left",
                    Sources: ["key.left"]
                )],
            Chords: [new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: []
                    )
                )]
        ));
        var tracker = new BindingChordTracker(profile: profile);
        var press = InputSignal.Press(source: "key.left");
        var release = InputSignal.Release(source: "key.left");

        Assert.True(condition: tracker.Apply(signal: in press));
        Assert.False(condition: tracker.Apply(signal: in press));
        Assert.True(condition: tracker.Apply(signal: in release));
        Assert.False(condition: tracker.Apply(signal: in release));
    }
    [Fact]
    public void MultiSourceModifierStaysHeldWhileOneOfItsSourcesRemainsDown() {
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [new BindingModifierDefinition(
                    Id: "wheel",
                    Sources: ["gamepad.leftShoulder", "keyboard.tab"]
                )],
            Chords: [new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "base",
                        Entries: []
                    )
                )]
        ));
        var tracker = new BindingChordTracker(profile: profile);

        // The FIRST source to press joins the held order.
        Assert.True(condition: tracker.Apply(signal: InputSignal.Press(source: "gamepad.leftShoulder")));
        Assert.Equal(
            expected: [0],
            actual: tracker.HeldOrder.ToArray()
        );

        // A second source pressing while the modifier is already held is a no-op (still one held modifier).
        Assert.False(condition: tracker.Apply(signal: InputSignal.Press(source: "keyboard.tab")));
        Assert.Equal(
            expected: [0],
            actual: tracker.HeldOrder.ToArray()
        );

        // Releasing the FIRST source while the SECOND is still down does not release the modifier.
        Assert.False(condition: tracker.Apply(signal: InputSignal.Release(source: "gamepad.leftShoulder")));
        Assert.Equal(
            expected: [0],
            actual: tracker.HeldOrder.ToArray()
        );

        // Releasing the LAST down source releases the modifier.
        Assert.True(condition: tracker.Apply(signal: InputSignal.Release(source: "keyboard.tab")));
        Assert.Equal(
            expected: 0,
            actual: tracker.HeldOrder.Length
        );
    }
    [Fact]
    public void MultiSourceRowPressesAndReleasesFromEitherControlIndependently() {
        var bindings = Bindings(entries: [
            new BindingPageEntryDefinition(
                Sources: ["gamepad.buttonSouth", "keyboard.space"],
                Command: ActionCommand
            ),
            new BindingPageEntryDefinition(
                Sources: ["gamepad.buttonSouth", "keyboard.space"],
                Command: ActionCommand,
                ActivateOn: CommandPhase.Completed
            ),
        ]);
        var router = Router(
            bindings: bindings,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        router.Capture(signal: InputSignal.Press(source: "gamepad.buttonSouth"));
        var padPress = Assert.Single(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries;

        Assert.Contains(
            collection: padPress,
            filter: e => (e.Dispatch && (e.Phase == CommandPhase.Started))
        );

        router.Capture(signal: InputSignal.Release(source: "gamepad.buttonSouth"));
        var padRelease = router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes;

        Assert.NotEmpty(collection: padRelease);
        Assert.Contains(
            collection: padRelease[0].Entries,
            filter: e => (e.Dispatch && (e.Phase == CommandPhase.Completed))
        );

        // The keyboard source presses and releases on its own, unaffected by the gamepad source's earlier cycle.
        router.Capture(signal: InputSignal.Press(source: "keyboard.space"));
        var keyPress = Assert.Single(collection: router.SnapshotForTick(
            tick: 3UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries;

        Assert.Contains(
            collection: keyPress,
            filter: e => (e.Dispatch && (e.Phase == CommandPhase.Started))
        );

        router.Capture(signal: InputSignal.Release(source: "keyboard.space"));
        var keyRelease = router.SnapshotForTick(
            tick: 4UL,
            windowEndTick: ulong.MaxValue
        ).Lanes;

        Assert.NotEmpty(collection: keyRelease);
        Assert.Contains(
            collection: keyRelease[0].Entries,
            filter: e => (e.Dispatch && (e.Phase == CommandPhase.Completed))
        );
    }
    [Fact]
    public void OrderedModifierReassertionRestoresThePageButDoesNotFireItsCommandChord() {
        var profile = BindingProfile.Compile(
            document: new BindingProfileDocument(
                Version: BindingProfileDocument.CurrentVersion,
                Modifiers: [
                    new BindingModifierDefinition(
                        Id: "first",
                        Sources: ["key.first"]
                    ),
                    new BindingModifierDefinition(
                        Id: "second",
                        Sources: ["key.second"]
                    ),
                ],
                Chords: [
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: [],
                        Page: new BindingPageDefinition(
                            Id: "base",
                            Entries: []
                        )
                    ),
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: ["first"],
                        Command: new BindingCommandDefinition(Command: ActionCommand)
                    ),
                    new BindingChordDefinition(
                        Group: "play",
                        Chord: ["first", "second"],
                        Page: new BindingPageDefinition(
                            Id: "held-page",
                            Entries: [
                            new BindingPageEntryDefinition(
                                    Sources: ["key.drive"],
                                    Channel: new ChannelRef.Name(Value: "movement")
                                ),
                        ]
                        )
                    ),
                ]
            ),
            channelCommandName: static _ => ChannelCommand
        );
        var bindings = new PagedInputBindings(profile: profile);
        var router = Router(
            bindings: bindings,
            registry: out var registry,
            definitions: [
                (ActionCommand, CommandValueKind.Digital),
                (ChannelCommand, CommandValueKind.Axis1D),
            ]
        );

        router.Capture(signal: InputSignal.Reassert(source: "key.first"));
        router.Capture(signal: InputSignal.Reassert(source: "key.second"));
        router.Capture(signal: InputSignal.Reassert(source: "key.drive"));
        var snapshot = router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        );

        Assert.Equal(
            expected: "held-page",
            actual: bindings.ViewFor(slot: 0).PageId
        );
        var recovered = Assert.Single(collection: Assert.Single(collection: snapshot.Lanes).Entries);

        Assert.True(condition: registry.TryGetId(
            id: out var channelId,
            name: ChannelCommand
        ));
        Assert.True(condition: registry.TryGetId(
            id: out var actionId,
            name: ActionCommand
        ));
        Assert.Equal(
            expected: channelId,
            actual: recovered.CommandId
        );
        Assert.DoesNotContain(
            collection: snapshot.Lanes.SelectMany(selector: static lane => lane.Entries),
            filter: entry => (entry.CommandId == actionId)
        );
    }
    [Fact]
    public void ReleaseAfterReloadCannotFireANewReleaseOnlyCommand() {
        var initial = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: ["key.hold"],
                Command: ActionCommand
            )]);
        var router = Router(
            bindings: initial,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        router.Capture(signal: InputSignal.Press(source: "key.hold"));
        _ = router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        );
        initial.Reload(profile: Profile(entries: [new BindingPageEntryDefinition(
                Sources: ["key.hold"],
                Command: ActionCommand,
                ActivateOn: CommandPhase.Completed
            )]));
        _ = router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        );

        router.Capture(signal: InputSignal.Reassert(source: "key.hold"));
        router.Capture(signal: InputSignal.Release(source: "key.hold"));

        Assert.Empty(collection: router.SnapshotForTick(
            tick: 3UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);
    }
    [Fact]
    public void ReloadCancelsRouterHoldsAndDropsDeferredActivatorEdges() {
        var bindings = Bindings(entries: [
            new BindingPageEntryDefinition(
                Sources: ["key.hold"],
                Command: ActionCommand
            ),
            new BindingPageEntryDefinition(
                Sources: null,
                Command: ActionCommand,
                Activator: new BindingActivatorDefinition(
                    Sequence: ["key.tap"],
                    Mode: BindingActivatorMode.Tapped
                )
            ),
        ]);
        var router = Router(
            bindings: bindings,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        router.Capture(signal: InputSignal.Press(source: "key.hold"));
        _ = router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        );
        router.Capture(signal: InputSignal.Press(source: "key.tap"));
        _ = router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        );

        bindings.Reload(profile: Profile(entries: []));

        Assert.False(condition: router.IsCommandHeld(
            command: ActionCommand,
            slot: 0
        ));
        var cancellation = Assert.Single(
            Assert.Single(collection: router.SnapshotForTick(
                tick: 3UL,
                windowEndTick: ulong.MaxValue
            ).Lanes).Entries,
            predicate: static entry => (entry.Phase == CommandPhase.Canceled)
        );

        Assert.Equal(
            expected: "key.hold",
            actual: cancellation.Source
        );
        Assert.Empty(collection: bindings.DrainScheduledEdges());
    }
    [Fact]
    public void ResetAllDropsADeferredTappedRelease() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: null,
                Command: ActionCommand,
                Activator: new BindingActivatorDefinition(
                    Sequence: ["key.a"],
                    Mode: BindingActivatorMode.Tapped
                )
            )]);

        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.a")
        );
        bindings.ResetAll();

        Assert.Empty(collection: bindings.DrainScheduledEdges());
    }
    [Fact]
    public void ResetClearsTheChordConsumptionAndThePressLatches() {
        var bindings = new PagedInputBindings(profile: GroupProfile());

        _ = bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.left"),
            slot: 0
        );
        Assert.Null(@object: bindings.Resolve(
            pressesWithheld: false,
            signal: InputSignal.Press(source: "key.right"),
            slot: 0
        ));
        Assert.True(condition: bindings.SetActiveGroup(
            group: "editor",
            slot: 0
        ));
        bindings.Reset(slot: 0);

        // The latch is gone: the release answers from the page active NOW, not the one its press latched.
        Assert.Equal(
            actual: Assert.Single(collection: bindings.Resolve(
                pressesWithheld: false,
                signal: InputSignal.Release(source: "key.left"),
                slot: 0
            )!).Command,
            expected: EditorCommand
        );
        // And the chord no longer owns key.right, so its reassertion resolves instead of being swallowed.
        Assert.Equal(
            actual: Assert.Single(collection: bindings.Resolve(
                pressesWithheld: false,
                signal: Reassert(source: "key.right"),
                slot: 0
            )!).Command,
            expected: EditorCommand
        );
    }
    [Fact]
    public void ScheduledEdgeDrainReusesItsRetainedBuffer() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: null,
                Command: ActionCommand,
                Activator: new BindingActivatorDefinition(
                    Sequence: ["key.a", "key.b"],
                    Mode: BindingActivatorMode.Tapped
                )
            )]);

        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.a")
        );
        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.b")
        );
        var first = bindings.DrainScheduledEdges();

        Assert.Single(collection: first);
        Assert.Empty(collection: bindings.DrainScheduledEdges());

        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.a")
        );
        Resolve(
            bindings: bindings,
            signal: InputSignal.Press(source: "key.b")
        );
        var second = bindings.DrainScheduledEdges();

        Assert.Same(
            actual: second,
            expected: first
        );
        Assert.Single(collection: second);
    }
    [Fact]
    public void SuppressedTransientChannelSampleNeverBecomesCarriedState() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: ["mouse.motion.x"],
                Channel: new ChannelRef.Name(Value: "movement"),
                ActivateOn: CommandPhase.Completed
            )]);
        var router = Router(
            bindings: bindings,
            definitions: [(ChannelCommand, CommandValueKind.Axis1D)]
        );

        router.Capture(signal: InputSignal.Axis(
            source: "mouse.motion",
            value: new System.Numerics.Vector2(
                x: 4f,
                y: -2f
            ),
            transient: true
        ));
        var suppressed = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.False(condition: suppressed.Dispatch);
        Assert.False(condition: router.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));
        Assert.Empty(collection: router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);
    }
    [Fact]
    public void TappedActivatorFiresNowAndReleasesOnTheNextTick() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: null,
                Command: ActionCommand,
                Activator: new BindingActivatorDefinition(
                    Sequence: ["key.a", "key.b"],
                    Mode: BindingActivatorMode.Tapped
                )
            )]);
        var router = Router(
            bindings: bindings,
            definitions: [(ActionCommand, CommandValueKind.Digital)]
        );

        router.Capture(signal: InputSignal.Press(source: "key.a"));
        Assert.Empty(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);

        router.Capture(signal: InputSignal.Press(source: "key.b"));
        var pulse = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Started,
            actual: pulse.Phase
        );
        Assert.Equal(
            expected: CommandOrigin.Binding,
            actual: pulse.Origin
        );
        // A sequence activator has no ONE physical source to name — it is two presses — so the edge carries the
        // synthesized per-destination identity every binding-origin edge carries (BindingSourceIdentity). What the
        // tap actually depends on is that its release addresses the SAME identity: a different one on the release
        // edge would leave the destination's held contribution latched with nothing left to clear it.
        Assert.NotNull(@object: pulse.Source);
        Assert.True(condition: pulse.Dispatch);
        Assert.False(condition: router.IsCommandHeld(
            command: ActionCommand,
            slot: 0
        ));

        var release = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 3UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Completed,
            actual: release.Phase
        );
        Assert.Equal(
            expected: pulse.Source,
            actual: release.Source
        );
        Assert.False(condition: release.Dispatch);
        Assert.Empty(collection: router.SnapshotForTick(
            tick: 4UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);
    }
    [Fact]
    public void ToggleChannelFlipsOnPressAndIgnoresPhysicalRelease() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: ["key.toggle"],
                Channel: new ChannelRef.Name(Value: "movement"),
                Mode: BindingEntryMode.Toggle
            )]);
        var router = Router(
            bindings: bindings,
            definitions: [(ChannelCommand, CommandValueKind.Axis1D)]
        );

        router.Capture(signal: InputSignal.Press(source: "key.toggle"));
        var started = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Started,
            actual: started.Phase
        );
        Assert.Equal(
            expected: 1f,
            actual: started.Value.AsAxis1D
        );
        Assert.True(condition: router.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));

        router.Capture(signal: InputSignal.Release(source: "key.toggle"));
        var carried = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Active,
            actual: carried.Phase
        );
        Assert.True(condition: router.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));

        router.Capture(signal: InputSignal.Press(source: "key.toggle"));
        var stopped = Assert.Single(
            Assert.Single(collection: router.SnapshotForTick(
                tick: 3UL,
                windowEndTick: ulong.MaxValue
            ).Lanes).Entries,
            predicate: static entry => (entry.Phase == CommandPhase.Completed)
        );

        Assert.Equal(
            expected: 0f,
            actual: stopped.Value.AsAxis1D
        );
        Assert.False(condition: router.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));
        Assert.Empty(collection: router.SnapshotForTick(
            tick: 4UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);
    }
    [Fact]
    public void TransientAxisChannelReleasesOnTheFollowingTickInsteadOfBecomingHeld() {
        var bindings = Bindings(entries: [new BindingPageEntryDefinition(
                Sources: ["mouse.motion.x"],
                Channel: new ChannelRef.Name(Value: "movement")
            )]);
        var router = Router(
            bindings: bindings,
            definitions: [(ChannelCommand, CommandValueKind.Axis1D)]
        );

        router.Capture(signal: InputSignal.Axis(
            source: "mouse.motion",
            value: new System.Numerics.Vector2(
                x: 4f,
                y: -2f
            ),
            transient: true
        ));
        var active = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Active,
            actual: active.Phase
        );
        Assert.Equal(
            expected: 4f,
            actual: active.Value.AsAxis1D
        );
        Assert.True(condition: active.Dispatch);
        Assert.False(condition: router.IsCommandHeld(
            command: ChannelCommand,
            slot: 0
        ));

        var released = Assert.Single(collection: Assert.Single(collection: router.SnapshotForTick(
            tick: 2UL,
            windowEndTick: ulong.MaxValue
        ).Lanes).Entries);

        Assert.Equal(
            expected: CommandPhase.Completed,
            actual: released.Phase
        );
        Assert.Equal(
            expected: 0f,
            actual: released.Value.AsAxis1D
        );
        Assert.True(condition: released.Dispatch);
        Assert.Empty(collection: router.SnapshotForTick(
            tick: 3UL,
            windowEndTick: ulong.MaxValue
        ).Lanes);
    }
    [Fact]
    public async Task ViewForRemainsProfileCoherentDuringConcurrentReloads() {
        var first = Profile(
            entries: [],
            pageId: "first"
        );
        var second = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "second",
                        Entries: []
                    )
                ),
                new BindingChordDefinition(
                    Group: "menu",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "menu",
                        Entries: []
                    )
                ),
            ]
        ));
        var bindings = new PagedInputBindings(profile: second);

        Assert.True(condition: bindings.SetActiveGroup(
            group: "menu",
            slot: 0
        ));

        var reload = Task.Run(
            action: () => {
                for (var index = 0; (index < 50_000); index++) {
                    bindings.Reload(profile: (((index & 1) == 0)
                        ? second
                        : first));
                }
            },
            cancellationToken: TestContext.Current.CancellationToken
        );
        var read = Task.Run(
            action: () => {
                for (var index = 0; (index < 50_000); index++) {
                    var pageId = bindings.ViewFor(slot: 0).PageId;

                    Assert.True(condition: (pageId is "first" or "menu"));
                }
            },
            cancellationToken: TestContext.Current.CancellationToken
        );

        await Task.WhenAll(
            reload,
            read
        );
    }
    [Fact]
    public void WheelForAnswersFromTheLoadedProfileAlone() {
        var bindings = new PagedInputBindings(profile: WheelProfile(wheelId: "tools"));

        // A slot with no state answers from its group's resting page rather than establishing state to read.
        Assert.Equal(
            expected: "tools",
            actual: bindings.WheelFor(slot: 3)?.Id
        );

        bindings.Reload(profile: WheelProfile(wheelId: "belt"));

        Assert.Equal(
            expected: "belt",
            actual: bindings.WheelFor(slot: 3)?.Id
        );
        Assert.Equal(
            expected: "belt",
            actual: bindings.WheelFor(slot: 0)?.Id
        );
    }
    [Fact]
    public async Task WheelForNeverCreatesSlotStateBeneathTheSnapshotThread() {
        // WheelFor is called off the snapshot thread, once per presentation frame. A mutating read — one that
        // establishes slot state to answer from — races the snapshot thread over the SAME slot entry: the render
        // thread reads the loaded profile, builds a fresh state against it, and stores it AFTER the snapshot thread
        // has stored (and pressed a modifier into) its own. The chord is silently gone, and the very next signal
        // resolves against the resting page instead of the held one. ViewFor has the analogous test; this is
        // WheelFor's, and reverting WheelFor to the StateFor(slot) form fails it.
        var profile = BindingProfile.Compile(document: new BindingProfileDocument(
            Version: BindingProfileDocument.CurrentVersion,
            Modifiers: [new BindingModifierDefinition(
                    Id: "hold",
                    Sources: ["key.hold"]
                )],
            Chords: [
                new BindingChordDefinition(
                    Group: "play",
                    Chord: [],
                    Page: new BindingPageDefinition(
                        Id: "rest",
                        Entries: [new BindingPageEntryDefinition(
                                Sources: ["key.action"],
                                Command: ActionCommand
                            )]
                    )
                ),
                new BindingChordDefinition(
                    Group: "play",
                    Held: ["hold"],
                    Page: new BindingPageDefinition(
                        Id: "held",
                        Entries: [new BindingPageEntryDefinition(
                                Sources: ["key.action"],
                                Command: EditorCommand
                            )]
                    )
                ),
            ],
            Wheels: [new BindingWheelDefinition(
                    Id: "tools",
                    Group: "play",
                    HoldPages: ["held"],
                    Rings: [Ring(id: "inner")]
                )]
        ));
        var bindings = new PagedInputBindings(profile: profile);
        var reading = true;
        var reads = Task.Run(
            action: () => {
                while (Volatile.Read(location: ref reading)) {
                    _ = bindings.WheelFor(slot: 0);
                }
            },
            cancellationToken: TestContext.Current.CancellationToken
        );

        try {
            for (var index = 0; (index < 20_000); index++) {
                // Reload drops every slot state, so each pass re-opens the window the render thread can store into.
                bindings.Reload(profile: profile);
                _ = bindings.Resolve(
                    pressesWithheld: false,
                    signal: InputSignal.Press(source: "key.hold"),
                    slot: 0
                );

                var resolved = bindings.Resolve(
                    pressesWithheld: false,
                    signal: InputSignal.Press(source: "key.action"),
                    slot: 0
                );

                Assert.Equal(
                    actual: Assert.Single(collection: (resolved ?? [])).Command,
                    expected: EditorCommand
                );
                _ = bindings.Resolve(
                    pressesWithheld: false,
                    signal: InputSignal.Release(source: "key.action"),
                    slot: 0
                );
                _ = bindings.Resolve(
                    pressesWithheld: false,
                    signal: InputSignal.Release(source: "key.hold"),
                    slot: 0
                );
            }
        } finally {
            Volatile.Write(
                location: ref reading,
                value: false
            );
        }

        await reads;
    }

    private sealed class ConsolePrincipal : IPrincipalResolver {
        public Principal PrincipalOf(int slot) => Principal.Console;
    }
    private sealed class TestModule((string Name, CommandValueKind Kind)[] definitions) : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            foreach (var (name, kind) in definitions) {
                yield return CommandDefinition.Verb(
                    audience: CommandAudience.Anyone,
                    name: name,
                    description: "Binding behavior probe.",
                    valueKind: kind,
                    handler: static _ => CommandResult.None,
                    bindability: CommandBindability.Bindable
                );
            }
        }
    }
}
