using System.Numerics;

using Xunit;

using Puck.Assets.Documents;

namespace Puck.World.Schema.Tests;

/// <summary>
/// Laws for the authored camera-program vocabulary (<see cref="WorldCameraProgram"/>) — the ordered op list that
/// replaced the closed motion/aim/lens union. Every refusal is stated beside a one-value-different control that
/// validates, so a law can never pass because the whole document was malformed for some other reason.
/// </summary>
public sealed class WorldCameraProgramValidationLawTests {
    [Fact]
    public void FirstPersonRequiresAnEyeAndNonNegativeTransitionAndHideShell() {
        var eye = new WorldCameraProgramOp.FirstPerson(new Vector3(0f, 1.75f, 0.22f), new BindableScalar(0f));
        var control = Program("eye", eye, Fov());
        Refuses(Program("eye", eye with { EyePoint = new Vector3(float.NaN) }, Fov()), control, "eyePoint");
        Refuses(Program("eye", eye with { TransitionSeconds = -1f }, Fov()), control, "transitionSeconds");
        Refuses(Program("eye", eye with { HideRadius = -1f }, Fov()), control, "hideRadius");
        Refuses(Program("eye", eye with { Active = new BindableScalar(2f) }, Fov()), control, "active");
        Refuses(Program("eye", eye, eye, Fov()), control, "second 'firstPerson'");
    }
    [Fact]
    public void AClearanceAuthorsEveryParameterInItsDomainAndAnOrderedBandAfterAnAimedLookAt() {
        var aim = new WorldCameraProgramOp.LookAt(new WorldCameraSubject.Reference(), TargetOffset: new Vector3(x: 0f, y: 1f, z: 0f));
        var clearance = new WorldCameraProgramOp.Clearance(
            Cutaway: new BindableScalar(0f), EyeRadius: new BindableScalar(0.3f), SurfaceSkin: new BindableScalar(0.1f),
            MaxRise: new BindableScalar(0.35f), MinimumBoom: new BindableScalar(0.35f), FadeStart: new BindableScalar(1.25f),
            FadeEnd: new BindableScalar(0.45f), CloseTargetStartFraction: new BindableScalar(0.6f), CloseTargetFullFraction: new BindableScalar(0.2f),
            NearMargin: new BindableScalar(0.05f), RetractionSkin: new BindableScalar(0.05f), ObstructedTargetSkin: new BindableScalar(0f),
            CloseTargetOffset: new Vector3(x: 0f, y: 1.74f, z: 0f));
        var control = Program("close", aim, clearance, Fov());

        Refuses(Program("close", aim, clearance with { CloseTargetFullFraction = new BindableScalar(0.7f) }, Fov()), control, "closeTargetFullFraction");
        Refuses(Program("close", aim, clearance with { FadeEnd = new BindableScalar(2f) }, Fov()), control, "fadeEnd");
        Refuses(Program("close", aim, clearance with { MaxRise = new BindableScalar(2f) }, Fov()), control, "maxRise");
        Refuses(Program("close", aim, clearance with { EyeRadius = new BindableScalar(0f) }, Fov()), control, "eyeRadius");
        Refuses(Program("close", aim, clearance with { Cutaway = default }, Fov()), control, "cutaway");
        Refuses(Program("close", aim, clearance with { CloseTargetOffset = new Vector3(x: 0f, y: float.NaN, z: 0f) }, Fov()), control, "closeTargetOffset");
        Refuses(Program("close", aim with { Subject = null }, clearance, Fov()), control, "needs a 'lookAt'");
        Refuses(Program("close", clearance, aim, Fov()), control, "needs a 'lookAt'");
        Refuses(Program("close", aim, clearance, clearance, Fov()), control, "second 'clearance'");
    }

    // A document carrying ONE authored camera whose rig is the program under test. A camera row imposes no
    // interactivity rule of its own, so it is the honest place to state an op-level refusal. It rides the seat's body,
    // so a program's `reference` names something.
    private static WorldDefinition DocumentWithCamera(WorldCameraProgram rig, WorldAnchor? anchor = null) => (Fixtures.BuildDocument() with {
        CamerasRaw = [
            new WorldCamera(
            Name: "probe",
            Anchor: (anchor ?? new WorldAnchor.Seat()),
            Rig: rig,
            RenderWidth: 320u,
            RenderHeight: 240u
        ),
        ],
    });
    private static WorldCameraProgramOp Fov(float radians = 0.9f) => new WorldCameraProgramOp.FieldOfView(FieldOfViewRadians: new BindableScalar(literal: radians));
    private static WorldCameraProgram Program(string name, params WorldCameraProgramOp[] operations) => new(
        Name: name,
        Operations: operations,
        Version: WorldCameraProgram.CurrentVersion
    );
    private static void Refuses(WorldCameraProgram denied, WorldCameraProgram control, string expected) {
        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: DocumentWithCamera(rig: denied),
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: expected
        );
        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: DocumentWithCamera(rig: control),
                reason: out var controlReason
            ),
            userMessage: controlReason
        );
    }

    [Fact]
    public void ABlendCycleIsRefusedByNameWithItsTrail() {
        var denied = (Fixtures.BuildDocument() with {
            CamerasRaw = [
                new WorldCamera(
                Name: "left",
                Anchor: null,
                RenderWidth: 320u,
                RenderHeight: 240u,
                Rig: Program(
                    "left-rig",
                    new WorldCameraProgramOp.Blend(
                        A: "right-rig",
                        B: "right-rig",
                        Weight: new BindableScalar(literal: 0.5f)
                    ),
                    Fov()
                )
            ),
                new WorldCamera(
                Name: "right",
                Anchor: null,
                RenderWidth: 320u,
                RenderHeight: 240u,
                Rig: Program(
                    "right-rig",
                    new WorldCameraProgramOp.Blend(
                        A: "left-rig",
                        B: "left-rig",
                        Weight: new BindableScalar(literal: 0.5f)
                    ),
                    Fov()
                )
            ),
            ],
        });

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: denied,
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "cycles back to a program already being blended"
        );
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "-> 'right-rig' -> 'left-rig'"
        );

        // Control: the identical pair with one blend removed resolves and validates.
        var control = (denied with {
            CamerasRaw = [
                denied.Cameras[0],
                (denied.Cameras[1] with { Rig = Program(
                "right-rig",
                Fov()
            ) }),
            ],
        });

        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: control,
                reason: out var controlReason
            ),
            userMessage: controlReason
        );
    }
    // The blend namespace is the whole document's program table — every cameras[].rig plus views.seatRig and
    // views.cameraRig — so a dangling name and a cycle are both cross-program facts.
    [Fact]
    public void ABlendNamingAnUndeclaredProgramIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.Blend(
                A: Fixtures.StandardSeatRig.Name,
                B: Fixtures.StandardSeatRig.Name,
                Weight: new BindableScalar(literal: 0.5f)
            ),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.Blend(
                A: "no-such-program",
                B: Fixtures.StandardSeatRig.Name,
                Weight: new BindableScalar(literal: 0.5f)
            ),
            Fov()
        ),
        expected: "names undeclared camera program 'no-such-program'"
    );
    [Fact]
    public void AClampPitchAfterTheOrbitItGovernsIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.ClampPitch(
                MaxPitch: 1f,
                MinPitch: -1f
            ),
            new WorldCameraProgramOp.Orbit(
                Distance: 4f,
                Yaw: new BindableScalar(literal: 0f),
                Pitch: new BindableScalar(literal: 0f)
            ),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.Orbit(
                Distance: 4f,
                Yaw: new BindableScalar(literal: 0f),
                Pitch: new BindableScalar(literal: 0f)
            ),
            new WorldCameraProgramOp.ClampPitch(
                MaxPitch: 1f,
                MinPitch: -1f
            ),
            Fov()
        ),
        expected: "'clampPitch' must precede the 'orbit' op it governs"
    );
    // A blend resolves a program by name alone, so two programs under one name resolve nothing honestly.
    [Fact]
    public void ADuplicatedProgramNameIsRefusedByName() {
        var denied = (Fixtures.BuildDocument() with {
            CamerasRaw = [
                new WorldCamera(
                Name: "left",
                Anchor: null,
                RenderWidth: 320u,
                RenderHeight: 240u,
                Rig: Program(
                    "shared-rig",
                    Fov()
                )
            ),
                new WorldCamera(
                Name: "right",
                Anchor: null,
                RenderWidth: 320u,
                RenderHeight: 240u,
                Rig: Program(
                    "shared-rig",
                    Fov()
                )
            ),
            ],
        });

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: denied,
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "'shared-rig' is duplicated across the document's camera programs"
        );

        // Control: the identical pair under distinct program names validates.
        var control = (denied with {
            CamerasRaw = [
                denied.Cameras[0],
                (denied.Cameras[1] with { Rig = Program(
                "right-rig",
                Fov()
            ) }),
            ],
        });

        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: control,
                reason: out var controlReason
            ),
            userMessage: controlReason
        );
    }
    // A program's identity is its name and its version; a blank name or an unknown version refuses by name.
    [InlineData("name", ".name is required")]
    [InlineData("version", "must be 'puck.camera.program.v1'")]
    [Theory]
    public void AMalformedProgramIdentityIsRefusedByName(string member, string expected) {
        var control = Program(
            "probe-rig",
            Fov()
        );

        Refuses(
            control: control,
            denied: ((member == "name")
                ? (control with { Name = "  " })
                : (control with { Version = "puck.camera.v0" })),
            expected: expected
        );
    }
    [Fact]
    public void ANegativeFocusDistanceIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.LookAt(
                Subject: null,
                FocusDistance: 1f
            ),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.LookAt(
                Subject: null,
                FocusDistance: -1f
            ),
            Fov()
        ),
        expected: ".focusDistance must be finite and non-negative"
    );
    [Fact]
    public void ANonPositiveOrbitDistanceIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.Orbit(
                Distance: 4f,
                Yaw: new BindableScalar(literal: 0f),
                Pitch: new BindableScalar(literal: 0f)
            ),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.Orbit(
                Distance: 0f,
                Yaw: new BindableScalar(literal: 0f),
                Pitch: new BindableScalar(literal: 0f)
            ),
            Fov()
        ),
        expected: ".distance must be finite and positive"
    );
    [Fact]
    public void AProgramRoundTripsThroughTheDocumentWire() {
        var document = DocumentWithCamera(rig: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.WorldPoint(Point: new DocumentVector3(
                x: 1f,
                y: 2f,
                z: 3f
            ))),
            new WorldCameraProgramOp.ClampPitch(
                MaxPitch: 1f,
                MinPitch: -1f
            ),
            new WorldCameraProgramOp.Orbit(
                Distance: 4f,
                Yaw: new BindableScalar(literal: 0.25f),
                Pitch: new BindableScalar(literal: 0.5f),
                PivotOffset: new DocumentVector3(
                    x: 0f,
                    y: 1f,
                    z: 0f
                )
            ),
            new WorldCameraProgramOp.LookAt(
                Subject: new WorldCameraSubject.Reference(),
                TargetOffset: new DocumentVector3(
                    x: 0f,
                    y: 1f,
                    z: 0f
                ),
                WorldAxes: true
            ),
            Fov(radians: 0.6f),
            new WorldCameraProgramOp.Dynamics(Row: "probe")
        ));
        var round = WorldDefinitionSerialization.Deserialize(utf8Json: WorldDefinitionSerialization.Serialize(definition: document));

        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: round,
                reason: out var reason
            ),
            userMessage: reason
        );

        var rig = round.Cameras[0].Rig;

        Assert.Equal(
            expected: "probe-rig",
            actual: rig.Name
        );
        Assert.Equal(
            expected: 6,
            actual: rig.Operations.Count
        );
        Assert.Equal(
            actual: rig.Operations.Select(selector: static op => op.Opcode),
            expected: ["anchor", "clampPitch", "orbit", "lookAt", "fieldOfView", "dynamics"]
        );
        Assert.Equal(
            expected: 0.5f,
            actual: rig.OrbitOp!.Pitch.Value.Literal
        );
        Assert.Equal(
            expected: "probe",
            actual: rig.DynamicsOp!.Row
        );
        Assert.Equal(
            expected: new Vector3(
                x: 1f,
                y: 2f,
                z: 3f
            ),
            actual: ((WorldCameraSubject.WorldPoint)rig.AnchorOp!.Subject).Point.Value
        );
    }
    [Fact]
    public void AProgramWithNoRenderedFieldOfViewIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.Offset(Value: new DocumentVector3(value: Vector3.Zero))
        ),
        expected: "must include a 'fov' op"
    );
    // A seat rig that reaches an orbit op takes live yaw and pitch input, which seatControl bounds, so it needs one. A
    // rig that reaches none frames a fixed view and validates without.
    [Fact]
    public void ASeatRigNeedsSeatControlOnlyWhereItReachesAnOrbitOp() {
        var orbitWithoutControl = (Fixtures.BuildDocument() with {
            ViewsRaw = (Fixtures.BuildDocument().Views with { SeatControlRaw = null }),
        });
        var fixedWithoutControl = (Fixtures.BuildDocument() with {
            ViewsRaw = (Fixtures.BuildDocument().Views with {
                SeatControlRaw = null,
                SeatRigRaw = Program(
                    "seatFixed",
                    Fov()
                ),
            }),
        });

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(
            definition: orbitWithoutControl,
            reason: out var reason
        ));
        Assert.Contains(
            actualString: reason,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "views.seatControl is required beside a views.seatRig that reaches an 'orbit' op"
        );
        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: fixedWithoutControl,
                reason: out var fixedReason
            ),
            userMessage: fixedReason
        );
        Assert.True(
            condition: WorldDefinitionValidator.TryValidateLocally(
                definition: Fixtures.BuildDocument(),
                reason: out var controlReason
            ),
            userMessage: controlReason
        );
    }
    [Fact]
    public void ASecondAnchorOpIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Reference()),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Reference()),
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Reference()),
            Fov()
        ),
        expected: "second 'anchor' op"
    );
    [Fact]
    public void ASubjectNamingAnUndeclaredPlacementIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Reference()),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Placement(PlacementId: "no-such-placement")),
            Fov()
        ),
        expected: "placementId 'no-such-placement' names no placement row"
    );
    [Fact]
    public void ABodySubjectOutsideThePopulationIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Seat()),
            new WorldCameraProgramOp.LookAt(Subject: new WorldCameraSubject.Seat(Number: 1, PartId: "head")),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Entity(Index: -1)),
            Fov()
        ),
        expected: ".subject.index -1 is outside"
    );
    // An unanchored camera stands in the world frame, so a program of its naming `reference` names nothing: the author
    // meant a body or a placement, which the program names itself.
    [Fact]
    public void AnUnanchoredCameraNamingItsReferenceIsRefusedByName() {
        var rig = Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Reference()),
            Fov()
        );
        var unanchored = (DocumentWithCamera(rig: rig) with {
            CamerasRaw = [DocumentWithCamera(rig: rig).Cameras[0] with { Anchor = null }],
        });

        Assert.False(condition: WorldDefinitionValidator.TryValidateLocally(definition: unanchored, reason: out var reason));
        Assert.Contains(actualString: reason, comparisonType: StringComparison.Ordinal, expectedSubstring: "names its 'reference'");
        Assert.True(condition: WorldDefinitionValidator.TryValidateLocally(definition: DocumentWithCamera(rig: rig), reason: out var controlReason), userMessage: controlReason);
    }
    [Fact]
    public void AnAnchorOpAwayFromTheFrontIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Reference()),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            Fov(),
            new WorldCameraProgramOp.Anchor(Subject: new WorldCameraSubject.Reference())
        ),
        expected: "'anchor' must be the first operation"
    );
    [Fact]
    public void AnEmptyOperationListIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            Fov()
        ),
        denied: Program("probe-rig"),
        expected: $"operations count must be within 1..{WorldCameraProgram.MaxOperations}"
    );
    [Fact]
    public void AnInvertedClampPitchBandIsRefusedByName() => Refuses(
        control: Program(
            "probe-rig",
            new WorldCameraProgramOp.ClampPitch(
                MaxPitch: 1f,
                MinPitch: -1f
            ),
            Fov()
        ),
        denied: Program(
            "probe-rig",
            new WorldCameraProgramOp.ClampPitch(
                MaxPitch: -1f,
                MinPitch: 1f
            ),
            Fov()
        ),
        expected: "minPitch must be strictly less than maxPitch"
    );
    [Fact]
    public void AnUnknownOpcodeIsRefusedByName() {
        var document = DocumentWithCamera(rig: Program(
            "probe-rig",
            Fov()
        ));
        var json = System.Text.Encoding.UTF8.GetString(bytes: WorldDefinitionSerialization.Serialize(definition: document))
            .Replace(
            comparisonType: StringComparison.Ordinal,
            newValue: "\"$type\": \"dolly\"",
            oldValue: "\"$type\": \"fieldOfView\""
        );

        _ = Assert.ThrowsAny<Exception>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: System.Text.Encoding.UTF8.GetBytes(s: json)));
    }
    [Fact]
    public void AnUnmappedMemberIsRefusedByName() {
        var document = DocumentWithCamera(rig: Program(
            "probe-rig",
            Fov()
        ));
        var json = System.Text.Encoding.UTF8.GetString(bytes: WorldDefinitionSerialization.Serialize(definition: document))
            .Replace(
            comparisonType: StringComparison.Ordinal,
            newValue: "\"$type\": \"fieldOfView\", \"smoothRate\": 6",
            oldValue: "\"$type\": \"fieldOfView\""
        );

        var thrown = Assert.ThrowsAny<Exception>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: System.Text.Encoding.UTF8.GetBytes(s: json)));

        Assert.Contains(
            actualString: thrown.Message,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "smoothRate"
        );

        // Control: the same document without the extra member parses.
        _ = WorldDefinitionSerialization.Deserialize(utf8Json: WorldDefinitionSerialization.Serialize(definition: document));
    }
    [Fact]
    public void MoreOperationsThanTheCeilingAreRefusedByName() {
        var operations = new List<WorldCameraProgramOp> { Fov() };

        while (operations.Count <= WorldCameraProgram.MaxOperations) {
            operations.Add(item: new WorldCameraProgramOp.Offset(Value: new DocumentVector3(value: Vector3.Zero)));
        }

        Refuses(
            control: Program(
                "probe-rig",
                [.. operations.Take(count: WorldCameraProgram.MaxOperations)]
            ),
            denied: Program(
                "probe-rig",
                [.. operations]
            ),
            expected: $"operations count must be within 1..{WorldCameraProgram.MaxOperations}"
        );
    }
}
