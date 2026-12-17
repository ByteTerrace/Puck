namespace Puck.Input.Devices;

/// <summary>Why a controller that is present does not work, or does not work fully. <c>world.devices</c> lists each one
/// after the devices, and the log names it once when it first applies.</summary>
/// <param name="Controller">The controller, as the operating system or Steam names it.</param>
/// <param name="Reason">What is missing and why, as a clause that follows the name, with what the player can do about it.</param>
public readonly record struct GamepadNotice(string Controller, string Reason);
