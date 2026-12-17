namespace Puck.Input.Devices;

/// <summary>
/// The digital buttons of a normalized controller, as a bit set. Face buttons use a platform-neutral
/// South/East/West/North vocabulary so bindings stay family-agnostic: South is the bottom face button (Xbox A,
/// PlayStation cross, Switch B-position), and so on clockwise.
/// </summary>
[Flags]
public enum GamepadButtons : uint {
    /// <summary>No buttons pressed.</summary>
    None = 0u,
    /// <summary>The bottom face button (Xbox A / PlayStation Cross / Switch B).</summary>
    ButtonSouth = (1u << 0),
    /// <summary>The right face button (Xbox B / PlayStation Circle / Switch A).</summary>
    ButtonEast = (1u << 1),
    /// <summary>The left face button (Xbox X / PlayStation Square / Switch Y).</summary>
    ButtonWest = (1u << 2),
    /// <summary>The top face button (Xbox Y / PlayStation Triangle / Switch X).</summary>
    ButtonNorth = (1u << 3),
    /// <summary>The up direction of the directional pad.</summary>
    DpadUp = (1u << 4),
    /// <summary>The down direction of the directional pad.</summary>
    DpadDown = (1u << 5),
    /// <summary>The left direction of the directional pad.</summary>
    DpadLeft = (1u << 6),
    /// <summary>The right direction of the directional pad.</summary>
    DpadRight = (1u << 7),
    /// <summary>The left shoulder (bumper) button.</summary>
    LeftShoulder = (1u << 8),
    /// <summary>The right shoulder (bumper) button.</summary>
    RightShoulder = (1u << 9),
    /// <summary>The left stick click.</summary>
    LeftStickPress = (1u << 10),
    /// <summary>The right stick click.</summary>
    RightStickPress = (1u << 11),
    /// <summary>The back / view / minus button.</summary>
    Back = (1u << 12),
    /// <summary>The start / menu / plus button.</summary>
    Start = (1u << 13),
    /// <summary>The guide / home button.</summary>
    Guide = (1u << 14),
    /// <summary>The touchpad click (DualShock 4 / DualSense); no equivalent on Xbox or Switch Pro pads.</summary>
    Touchpad = (1u << 15),
    /// <summary>The microphone mute button (DualSense); no equivalent on Xbox or Switch Pro pads.</summary>
    Mute = (1u << 16),
    /// <summary>The left rear grip paddle (Steam Controller lower-left grip, Triton and Steam Deck L5, DualSense Edge left back button).</summary>
    LeftGrip = (1u << 17),
    /// <summary>The right rear grip paddle (Steam Controller lower-right grip, Triton and Steam Deck R5, DualSense Edge right back button).</summary>
    RightGrip = (1u << 18),
    /// <summary>The upper left rear grip paddle (Steam Controller Triton and Steam Deck L4), the pair of <see cref="LeftGrip"/> on a pad with four rear paddles.</summary>
    LeftUpperGrip = (1u << 19),
    /// <summary>The upper right rear grip paddle (Steam Controller Triton and Steam Deck R4), the pair of <see cref="RightGrip"/> on a pad with four rear paddles.</summary>
    RightUpperGrip = (1u << 20),
    /// <summary>The Quick Access Menu (QAM "…") button (Steam Controller Triton, Steam Deck); a second system button distinct from the <see cref="Guide"/> Steam/home button. No equivalent on Xbox, DualSense, or Switch Pro pads.</summary>
    QuickAccess = (1u << 21),
    /// <summary>The left trackpad click (Steam Controller, Triton and Steam Deck); the right trackpad click reuses <see cref="Touchpad"/>, so a device with two clickable pads reports both.</summary>
    TouchpadLeft = (1u << 22),
    /// <summary>The capture or share button (Switch Pro Capture).</summary>
    Capture = (1u << 23),
    /// <summary>The left function button (DualSense Edge Fn, left of the touchpad).</summary>
    LeftFunction = (1u << 24),
    /// <summary>The right function button (DualSense Edge Fn, right of the touchpad).</summary>
    RightFunction = (1u << 25),
    /// <summary>The left trigger's full-pull switch (Steam Controller, Triton and Steam Deck), distinct from its analog travel.</summary>
    LeftTriggerClick = (1u << 26),
    /// <summary>The right trigger's full-pull switch (Steam Controller, Triton and Steam Deck), distinct from its analog travel.</summary>
    RightTriggerClick = (1u << 27),
    /// <summary>A finger resting on the left stick's capacitive cap (Steam Controller Triton, Steam Deck).</summary>
    LeftStickTouch = (1u << 28),
    /// <summary>A finger resting on the right stick's capacitive cap (Steam Controller Triton, Steam Deck).</summary>
    RightStickTouch = (1u << 29),
    /// <summary>A hand on the left grip's capacitive sensor (Steam Controller Triton).</summary>
    LeftGripTouch = (1u << 30),
    /// <summary>A hand on the right grip's capacitive sensor (Steam Controller Triton).</summary>
    // KEEP IN SYNC: adding a flag here requires bumping GamepadButtonEdges.Count (one press-stamp slot per
    // bit), or the coalescer faults the device on the new button's first press. Every bit of the uint is now
    // used, so a further flag widens the enum.
    RightGripTouch = (1u << 31),
}
