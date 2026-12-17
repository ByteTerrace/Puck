using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Gamepad;

/// <summary>An opened evdev gamepad node.</summary>
internal interface IEvdevDevice : IDisposable {
    /// <summary>Whether the node takes rumble: the device offers it and this process may write the node.</summary>
    bool CanRumble { get; }

    /// <summary>Waits for events and reads them. It sleeps until the device reports something.</summary>
    /// <param name="buffer">The buffer that receives the events.</param>
    /// <param name="cancellationToken">The token that ends the wait.</param>
    /// <returns>The number of events read, at least one.</returns>
    /// <exception cref="IOException">The device is gone.</exception>
    ValueTask<int> ReadAsync(Memory<EvdevEvent> buffer, CancellationToken cancellationToken);
    /// <summary>Reads the keys now down.</summary>
    /// <returns>The keys.</returns>
    EvdevCodeSet ReadKeys();
    /// <summary>Reads an axis' range and current value.</summary>
    /// <param name="axis">The axis code.</param>
    /// <returns>The axis.</returns>
    EvdevAxis ReadAxis(ushort axis);
    /// <summary>Plays a dual-motor rumble in place of the last one. The call can block while the device's driver answers: a
    /// virtual pad's driver is another process.</summary>
    /// <param name="strong">The low-frequency motor, 0..65535.</param>
    /// <param name="weak">The high-frequency motor, 0..65535.</param>
    /// <param name="milliseconds">How long it plays; the motors also stop when both are zero.</param>
    /// <returns>Whether the device took it.</returns>
    bool TryRumble(ushort strong, ushort weak, ushort milliseconds);
}
