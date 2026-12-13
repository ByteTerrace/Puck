using System.Buffers.Binary;
using System.Runtime.CompilerServices;

namespace Puck.AdvancedGamingBrick;

internal static class AgbArrayAccess {
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Read(byte[] array, uint index, int width) {
        return width switch {
            1 => array[index],
            2 => BinaryPrimitives.ReadUInt16LittleEndian(source: array.AsSpan(start: ((int)index))),
            _ => BinaryPrimitives.ReadUInt32LittleEndian(source: array.AsSpan(start: ((int)index))),
        };
    }
    internal static void Write(byte[] array, uint index, int width, uint value) {
        if (width == 1) {
            array[index] = ((byte)value);
        } else if (width == 2) {
            BinaryPrimitives.WriteUInt16LittleEndian(
                destination: array.AsSpan(start: ((int)index)),
                value: ((ushort)value)
            );
        } else {
            BinaryPrimitives.WriteUInt32LittleEndian(
                destination: array.AsSpan(start: ((int)index)),
                value: value
            );
        }
    }
}
