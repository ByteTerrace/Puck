using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Puck.SignedDistance;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;

namespace Puck.World;

/// <content>
/// <c>body.rig</c> names authoritative input alongside a body-rooted creation look's live animation state.
/// Input and the seat's guess readings answer headlessly too; animation reads the presentation's
/// <see cref="WorldCreationInstances"/> pool.
/// </content>
internal sealed partial class PlayerCommandModule {
    private static readonly CommandForms BodyRigForms = CommandForms.Of(verb: "body.rig", RigForm);
    private static readonly CommandForms BodyBonesForms = CommandForms.Of(verb: "body.bones", "[body] [file] [ticks]");
    // The longest window one body.bones arms: a minute at sixty ticks a second.
    private const int MaxBonesTicks = 3600;
    private static string Scalar(float value) => value.ToString(
        format: "0.00",
        provider: CultureInfo.InvariantCulture
    );
    private CommandResult RigHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "body.rig"
        )) {
            return tokenError!.Value;
        }

        if (instanceTarget.EffectiveCount > 2) {
            return BodyRigForms.Refuse();
        }
        if (!WorldArgs.TryParseIndex(
            args: in args,
            at: 0,
            min: 0,
            max: (Population.Capacity - 1),
            fallback: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[body.rig: body index must be an integer 0..{(Population.Capacity - 1)}]");
        }
        var shapeName = ((instanceTarget.EffectiveCount == 2) ? args[1].ToString() : null);
        // The input half is the routed authority's own read-back of the body, under the asking principal's Observe
        // grant: a named instance answers for itself, a seat for the authority it is routed to, any other body for
        // the boot world.
        if (instanceTarget.Instance is { } instance) {
            var instanceInput = WorldInputReadBack.Ask(
                caller: context.Principal,
                link: instance.SubmissionLink,
                query: new Puck.World.Protocol.WorldQuery.PlayerInput(Index: index)
            );

            return (instanceInput.Refused
                ? WorldInputReadBack.Result(answer: instanceInput)
                : new CommandResult(Output: $"[body.rig: body:{index} instance:{instance.Name} {instanceInput.Text} creation-rig=none]"));
        }
        var answer = ((index < PlayerRoster.MaxSlots)
            ? WorldInputReadBack.ForSeat(
                bootLink: m_link,
                caller: context.Principal,
                query: static entity => new Puck.World.Protocol.WorldQuery.PlayerInput(Index: entity),
                router: seatRouter,
                slot: index
            )
            : WorldInputReadBack.Ask(
                caller: context.Principal,
                link: m_link,
                query: new Puck.World.Protocol.WorldQuery.PlayerInput(Index: index)
            ));

        if (answer.Refused) {
            return WorldInputReadBack.Result(answer: answer);
        }

        var input = (answer.Text + ((index < PlayerRoster.MaxSlots) ? GuessReadings(slot: index) : string.Empty));
        var (pool, bodyIndex) = RigPool(index: index);

        if (
            !pool.TryBodyRig(
            bodyIndex: bodyIndex,
            shapeName: shapeName,
            state: out var state
        ) ||
            (state is null)
        ) {
            return new CommandResult(Output: $"[body.rig: body:{index} {input} creation-rig=none]");
        }

        var line = new StringBuilder();

        _ = line.Append(value: $"[body.rig: body:{index} {input} creation={state.Creation} speed={Scalar(value: state.Speed)} drivers={state.Drivers.Count} effectors={state.Effectors.Count}");

        foreach (var driver in state.Drivers) {
            _ = line.Append(value: $" driver:{driver.Name} phase={Scalar(value: driver.Phase)} weight={Scalar(value: driver.Weight)}{((driver.Source is { } source) ? $" source={source}" : string.Empty)}");
        }

        foreach (var effector in state.Effectors) {
            _ = line.Append(value: $" effector:{effector.Name} weight={Scalar(value: effector.Weight)} planted={effector.Contact} target={((effector.Target is { } target)
                ? new VectorText(decimals: 2, padded: true, value: target).ToString()
                : "none")}{((effector.Align is { } align)
                ? $" align={Scalar(value: align)} normal={new VectorText(decimals: 2, padded: true, value: effector.Normal)}"
                : string.Empty)} applied={Scalar(value: effector.Applied)} error={((effector.Error is { } error) ? Scalar(value: error) : "none")}");

            if (effector.Bones < Puck.World.Authoring.CreationEffectorDocument.MinChainBones) {
                _ = line.Append(value: $" bones={effector.Bones}");
            }
        }

        if (state.Shape is { } shape) {
            _ = line.Append(value: ((shape.Index < 0)
                ? $" shape:{shape.Name} none"
                : $" shape:{shape.Name} parent={(shape.Parent ?? "root")} delta={new VectorText(decimals: 2, padded: true, value: shape.Delta)} turn={Scalar(value: shape.TurnRadians)}"));
        }

        // The seat's guess layer, the pose its own view alone draws; the drivers above are the shared pose every other
        // reader sees. The read-back above already passed the seat's own input disclosure.
        if (pool.TryGuessRig(bodyIndex: bodyIndex, slot: out _, state: out var guessed) && (guessed is not null)) {
            foreach (var driver in guessed.Drivers) {
                if (driver.Source is { } source) { _ = line.Append(value: $" layer:{driver.Name} phase={Scalar(value: driver.Phase)} source={source}"); }
            }
        }

        _ = line.Append(value: ']');

        return new CommandResult(Output: line.ToString());
    }
    // The creation pool that draws a body and its index there: a local seat's body is drawn by the scene of the
    // instance the seat stands in, under the entity index that instance gives it; any other body by the boot world's.
    private (WorldCreationInstances Pool, int BodyIndex) RigPool(int index) =>
        (((index < PlayerRoster.MaxSlots) && (m_screens.Presenter is { } presenter) && presenter.TrySeatScene(index: out _, scene: out var scene, slot: index))
            ? (scene.BodyStamps, seatRouter.Route(slot: index).EntityIndex)
            : (m_stamps, index));
    private CommandResult BonesHandler(CommandContext context, WireArgs args) {
        if (args.Count > 3) {
            return BodyBonesForms.Refuse();
        }
        if (args.Count == 3) {
            // A window: one read per tick for the next `ticks` ticks of the boot world, armed through the tick script
            // so each lands on its own tick however the line arrived.
            if (!int.TryParse(s: args[2].ToString(), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var ticks) || (ticks < 1) || (ticks > MaxBonesTicks)) {
                return CommandResult.Error(output: $"[body.bones: ticks must be an integer 1..{MaxBonesTicks}]");
            }
            if (tickScript is null) {
                return CommandResult.Error(output: "[body.bones: this World arms no tick script, so it reads one tick at a time]");
            }

            var first = (tickScript.CompletedTick + 1UL);
            var read = $"body.bones {args[0]} {args[1]}";
            var refusal = tickScript.Arm(lines: [.. Enumerable.Range(start: 0, count: ticks).Select(selector: offset => ((first + ((ulong)offset)), read))]);

            return ((refusal is null)
                ? new CommandResult(Output: $"[body.bones: armed {ticks} read(s), ticks {first}..{(first + ((ulong)ticks) - 1UL)}: {read}]")
                : CommandResult.Error(output: $"[body.bones: {refusal}]"));
        }
        if (!WorldArgs.TryParseIndex(
            args: in args,
            at: 0,
            min: 0,
            max: (Population.Capacity - 1),
            fallback: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[body.bones: body index must be an integer 0..{(Population.Capacity - 1)}]");
        }

        var (pool, bodyIndex) = RigPool(index: index);
        var bones = new List<WorldRigBone>();

        if (!pool.TryBodyBones(bodyIndex: bodyIndex, bones: bones, root: out var root)) {
            return new CommandResult(Output: $"[body.bones: body:{index} creation-rig=none]");
        }

        _ = pool.TryBodyRig(bodyIndex: bodyIndex, state: out var state);

        var tick = m_server.NextInputTick;

        if (args.Count == 2) {
            var path = args[1].ToString();

            try {
                File.AppendAllText(path: path, contents: BonesJson(bones: bones, index: index, root: root, state: state, tick: tick));
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)) {
                return CommandResult.Error(output: $"[body.bones: {exception.Message.ReplaceLineEndings(replacementText: " ")}]");
            }

            return new CommandResult(Output: $"[body.bones: body:{index} tick={tick} bones={bones.Count} appended to '{path}']");
        }

        var line = new StringBuilder();

        _ = line.Append(value: $"[body.bones: body:{index} tick={tick} root={new VectorText(decimals: 3, padded: false, value: root.Position)} bones={bones.Count}");

        foreach (var bone in bones) {
            _ = line.Append(value: $" {bone.Name}<{(bone.Parent ?? "root")} joint={new VectorText(decimals: 3, padded: false, value: bone.Joint)}");
        }

        _ = line.Append(value: ']');

        return new CommandResult(Output: line.ToString());
    }
    // One trace line (puck.body.bones.v1): the tick, the drawn root, every bone's joint, origin and attitude, and the
    // rig's effectors and drivers, world units and radians, ending in a line feed.
    private static string BonesJson(int index, ulong tick, DynamicTransform root, List<WorldRigBone> bones, WorldRigState? state) {
        var buffer = new ArrayBufferWriter<byte>();

        using (var json = new Utf8JsonWriter(bufferWriter: buffer)) {
            json.WriteStartObject();
            json.WriteString(propertyName: "schema", value: "puck.body.bones.v1");
            json.WriteNumber(propertyName: "tick", value: tick);
            json.WriteNumber(propertyName: "body", value: index);
            json.WriteStartObject(propertyName: "root");
            Vector(json: json, name: "position", value: root.Position);
            Quaternion(json: json, name: "rotation", value: root.Orientation);
            json.WriteNumber(propertyName: "scale", value: root.Scale);
            json.WriteEndObject();

            if (state is not null) {
                json.WriteNumber(propertyName: "speed", value: state.Speed);
            }

            json.WriteStartArray(propertyName: "bones");

            foreach (var bone in bones) {
                json.WriteStartObject();
                json.WriteString(propertyName: "name", value: bone.Name);
                json.WriteString(propertyName: "parent", value: bone.Parent);
                Vector(json: json, name: "joint", value: bone.Joint);
                Vector(json: json, name: "center", value: bone.Center);
                Quaternion(json: json, name: "rotation", value: bone.Turn);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray(propertyName: "effectors");

            foreach (var effector in (state?.Effectors ?? [])) {
                json.WriteStartObject();
                json.WriteString(propertyName: "name", value: effector.Name);
                json.WriteString(propertyName: "tip", value: effector.Tip);
                json.WriteNumber(propertyName: "weight", value: effector.Weight);
                json.WriteString(propertyName: "planted", value: effector.Contact);

                if (effector.Target is { } target) {
                    Vector(json: json, name: "target", value: target);
                }
                if (effector.Error is { } error) {
                    json.WriteNumber(propertyName: "error", value: error);
                }

                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteStartArray(propertyName: "drivers");

            foreach (var driver in (state?.Drivers ?? [])) {
                json.WriteStartObject();
                json.WriteString(propertyName: "name", value: driver.Name);
                json.WriteNumber(propertyName: "phase", value: driver.Phase);
                json.WriteNumber(propertyName: "weight", value: driver.Weight);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return (Encoding.UTF8.GetString(bytes: buffer.WrittenSpan) + "\n");

        static void Vector(Utf8JsonWriter json, string name, System.Numerics.Vector3 value) {
            json.WriteStartArray(propertyName: name);
            json.WriteNumberValue(value: value.X);
            json.WriteNumberValue(value: value.Y);
            json.WriteNumberValue(value: value.Z);
            json.WriteEndArray();
        }
        static void Quaternion(Utf8JsonWriter json, string name, System.Numerics.Quaternion value) {
            json.WriteStartArray(propertyName: name);
            json.WriteNumberValue(value: value.X);
            json.WriteNumberValue(value: value.Y);
            json.WriteNumberValue(value: value.Z);
            json.WriteNumberValue(value: value.W);
            json.WriteEndArray();
        }
    }
    // One reading for each led driver the world's creations author: whether this client offers the seat a guess and, when
    // it does, what the guess is and the figures it was decided from. The reading is the client's, so it answers headlessly,
    // where no creation is posed.
    private string GuessReadings(int slot) {
        var readings = new StringBuilder();

        foreach (var creation in m_client.Definition.Creations) {
            foreach (var driver in (creation.Document.Drivers ?? [])) {
                if (driver.Lead is not { } channel) { continue; }

                _ = readings.Append(value: $" guess:{creation.Id}.{driver.Name}[{channel}]={m_client.DescribeGuess(slot: slot, channel: channel)}");
            }
        }

        return readings.ToString();
    }
}
