using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Commands;
using Puck.Input;
using Puck.Input.Output;

namespace Puck.World.Client;

/// <summary>Applies the routed world's stick response and indicator color at the physical gamepad boundary.</summary>
public sealed class WorldGamepadPresentation(PlayerRoster roster, WorldSeatBindings bindings, GamepadManager gamepads) {
    [SideTable(reason: "the last indicator color accepted by each live output handle")]
    private readonly ConditionalWeakTable<IGamepadOutput, Indicator> m_indicators = new();

    /// <summary>Applies the routed definition's response before a stick sample becomes a command.</summary>
    public Vector2 ShapeStick(InputDeviceId device, bool right, Vector2 value) {
        var slot = roster.MappedSlot(device);
        bindings.GetRoutedState(slot, out var definition, out _);
        var defaults = definition.PlayerDefaults;
        var response = right ? defaults.RightStick : defaults.LeftStick;
        return response is { } stick
            ? GamepadNormalization.ShapeStick(value, stick.Deadzone, stick.Exponent, stick.Axial)
            : value;
    }

    /// <summary>Refreshes a connected device's indicator when its assigned seat or color changes.</summary>
    public void RefreshIndicator(InputDeviceId device) {
        if (!gamepads.TryGetOutput(device, out var output) || !output.Capabilities.HasFlag(GamepadOutputCapabilities.Led)) {
            return;
        }
        var slot = roster.MappedSlot(device);
        bindings.GetRoutedState(slot, out var definition, out _);
        var colors = definition.PlayerDefaults.ControllerColors;
        var hex = (colors is not null && (uint)slot < (uint)colors.Count) ? colors[slot] : null;
        var indicator = m_indicators.GetValue(output, static _ => new Indicator());
        if (indicator.Initialized && (indicator.Hex == hex)) {
            return;
        }
        var rgb = hex is null ? Vector3.Zero : WorldIdentity.ParseColor(hex, "#000000");
        var color = new LedColor((byte)MathF.Round(rgb.X * 255f), (byte)MathF.Round(rgb.Y * 255f), (byte)MathF.Round(rgb.Z * 255f));
        if (output.SetLed(in color)) {
            indicator.Hex = hex;
            indicator.Initialized = true;
        }
    }

    private sealed class Indicator {
        public string? Hex;
        public bool Initialized;
    }
}
