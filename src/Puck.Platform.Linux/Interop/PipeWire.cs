using System.Runtime.InteropServices;

namespace Puck.Platform.Linux.Interop;

/// <summary>libpipewire-0.3 bindings for one playback <c>pw_stream</c> on a <c>pw_main_loop</c>, plus the SPA layouts
/// its buffers and format parameter use.</summary>
/// <remarks>Every entry point is an exported, non-variadic symbol of libpipewire-0.3.so.0 (pipewire
/// src/pipewire/pipewire.h, main-loop.h, properties.h, stream.h); the library is the PipeWire client every current
/// desktop ships, loaded when a stream first opens, so a machine without it declines rather than failing to start. The
/// SPA builders and parsers are inline in the SPA headers, not exported, so the format parameter is laid here in the
/// POD wire format (spa/include/spa/pod/pod.h, builder.h): every POD an 8-byte header of body size and type, every body
/// padded to 8 bytes. The ids are the headers' enums at PipeWire 1.6, which are ABI and never renumbered. This code only
/// runs on Linux; the declarations compile everywhere.</remarks>
internal static unsafe partial class PipeWire {
    public const string Library = "libpipewire-0.3.so.0";
    // enum pw_direction (spa_direction): SPA_DIRECTION_OUTPUT, a stream that produces.
    public const uint DirectionOutput = 1;
    // PW_ID_ANY: no target object, so the session manager links the stream to the default sink.
    public const uint IdAny = 0xFFFFFFFF;
    // enum pw_stream_flags.
    public const uint StreamFlagAutoconnect = (1u << 0);
    public const uint StreamFlagMapBuffers = (1u << 2);
    // enum pw_stream_state.
    public const int StreamStateError = -1;
    public const int StreamStateUnconnected = 0;
    public const int StreamStateConnecting = 1;
    public const int StreamStatePaused = 2;
    public const int StreamStateStreaming = 3;
    // PW_VERSION_STREAM_EVENTS at PipeWire 1.6: the struct pw_stream_events that version lays out.
    public const uint StreamEventsVersion = 2;

    // enum spa_type (spa/utils/type.h).
    private const uint TypeId = 3;
    private const uint TypeInt = 4;
    private const uint TypeArray = 13;
    private const uint TypeObject = 15;
    private const uint TypeObjectFormat = 0x40003;
    // enum spa_param_type (spa/param/param.h): SPA_PARAM_EnumFormat.
    private const uint ParamEnumFormat = 3;
    // enum spa_format (spa/param/format.h): the format object's keys.
    private const uint FormatMediaType = 1;
    private const uint FormatMediaSubtype = 2;
    private const uint FormatAudioFormat = 0x10001;
    private const uint FormatAudioRate = 0x10003;
    private const uint FormatAudioChannels = 0x10004;
    private const uint FormatAudioPosition = 0x10005;
    // enum spa_media_type / spa_media_subtype: audio, raw.
    private const uint MediaTypeAudio = 1;
    private const uint MediaSubtypeRaw = 1;
    // enum spa_audio_format (spa/param/audio/raw.h): SPA_AUDIO_FORMAT_S16_LE, interleaved.
    private const uint AudioFormatS16LittleEndian = 0x103;
    // enum spa_audio_channel: front left, front right.
    private const uint AudioChannelFrontLeft = 3;
    private const uint AudioChannelFrontRight = 4;

    /// <summary>The bytes of the stereo s16 EnumFormat parameter <see cref="WriteStereoS16Format"/> lays.</summary>
    public const int StereoS16FormatBytes = 168;

    /// <summary>Lays the EnumFormat parameter spa_format_audio_raw_build builds for interleaved stereo s16 little-endian
    /// at <paramref name="rate"/>, front left then front right: an Object of type Format whose properties are the media
    /// type, subtype, sample format, rate, channel count and channel positions, in that order.</summary>
    /// <param name="destination">At least <see cref="StereoS16FormatBytes"/> bytes.</param>
    /// <param name="rate">The sample rate in frames per second.</param>
    public static void WriteStereoS16Format(Span<uint> destination, uint rate) {
        var words = destination[..(StereoS16FormatBytes / sizeof(uint))];
        var at = 0;

        words.Clear();
        // The object's header and body head: the body is everything after these two words.
        words[at++] = (StereoS16FormatBytes - 8);
        words[at++] = TypeObject;
        words[at++] = TypeObjectFormat;
        words[at++] = ParamEnumFormat;
        Scalar(at: ref at, key: FormatMediaType, type: TypeId, value: MediaTypeAudio, words: words);
        Scalar(at: ref at, key: FormatMediaSubtype, type: TypeId, value: MediaSubtypeRaw, words: words);
        Scalar(at: ref at, key: FormatAudioFormat, type: TypeId, value: AudioFormatS16LittleEndian, words: words);
        Scalar(at: ref at, key: FormatAudioRate, type: TypeInt, value: rate, words: words);
        Scalar(at: ref at, key: FormatAudioChannels, type: TypeInt, value: 2, words: words);
        // The positions: an Array whose body is its child POD's header (each element a 4-byte Id) and the elements.
        words[at++] = FormatAudioPosition;
        words[at++] = 0;
        words[at++] = 16;
        words[at++] = TypeArray;
        words[at++] = sizeof(uint);
        words[at++] = TypeId;
        words[at++] = AudioChannelFrontLeft;
        words[at++] = AudioChannelFrontRight;

        // One property: its key, no flags, and a 4-byte scalar POD padded to 8.
        static void Scalar(Span<uint> words, ref int at, uint key, uint type, uint value) {
            words[at++] = key;
            words[at++] = 0;
            words[at++] = sizeof(uint);
            words[at++] = type;
            words[at++] = value;
            at++;
        }
    }

    /// <summary>struct spa_dict_item.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DictItem {
        public byte* Key;
        public byte* Value;
    }
    /// <summary>struct spa_dict.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Dict {
        public uint Flags;
        public uint ItemCount;
        public DictItem* Items;
    }
    /// <summary>struct pw_buffer (stream.h): the stream's handle on one SPA buffer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Buffer {
        public SpaBuffer* SpaBuffer;
        public void* UserData;
        public ulong Size;
        /// <summary>For a playback stream, the frames the graph asks of this cycle; zero when it names none.</summary>
        public ulong Requested;
        public ulong Time;
    }
    /// <summary>struct spa_buffer (spa/buffer/buffer.h).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpaBuffer {
        public uint MetaCount;
        public uint DataCount;
        public void* Metas;
        public SpaData* Datas;
    }
    /// <summary>struct spa_data.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpaData {
        public uint Type;
        public uint Flags;
        public long Descriptor;
        public uint MapOffset;
        public uint MaxSize;
        public void* Data;
        public SpaChunk* Chunk;
    }
    /// <summary>struct spa_chunk: the valid region of one data member.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpaChunk {
        public uint Offset;
        public uint Size;
        public int Stride;
        public int Flags;
    }
    /// <summary>struct pw_stream_events at <see cref="StreamEventsVersion"/>: the version, then one callback per event in
    /// the header's order. A null callback is an event the stream does not hear.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct StreamEvents {
        public uint Version;
        public delegate* unmanaged[Cdecl]<void*, void> Destroy;
        public delegate* unmanaged[Cdecl]<void*, int, int, byte*, void> StateChanged;
        public void* ControlInfo;
        public void* IoChanged;
        public void* ParamChanged;
        public delegate* unmanaged[Cdecl]<void*, Buffer*, void> AddBuffer;
        public delegate* unmanaged[Cdecl]<void*, Buffer*, void> RemoveBuffer;
        public delegate* unmanaged[Cdecl]<void*, void> Process;
        public void* Drained;
        public void* Command;
        public void* TriggerDone;
    }

    [LibraryImport(Library)]
    public static partial void pw_init(int* argc, byte*** argv);
    [LibraryImport(Library)]
    public static partial byte* pw_get_library_version();
    [LibraryImport(Library)]
    public static partial nint pw_main_loop_new(Dict* props);
    [LibraryImport(Library)]
    public static partial nint pw_main_loop_get_loop(nint loop);
    [LibraryImport(Library)]
    public static partial int pw_main_loop_run(nint loop);
    [LibraryImport(Library)]
    public static partial int pw_main_loop_quit(nint loop);
    [LibraryImport(Library)]
    public static partial void pw_main_loop_destroy(nint loop);
    [LibraryImport(Library)]
    public static partial nint pw_properties_new_dict(Dict* dict);
    [LibraryImport(Library)]
    public static partial nint pw_stream_new_simple(nint loop, byte* name, nint props, StreamEvents* events, void* data);
    [LibraryImport(Library)]
    public static partial int pw_stream_connect(nint stream, uint direction, uint targetId, uint flags, void** parameters, uint parameterCount);
    [LibraryImport(Library)]
    public static partial Buffer* pw_stream_dequeue_buffer(nint stream);
    [LibraryImport(Library)]
    public static partial int pw_stream_queue_buffer(nint stream, Buffer* buffer);
    [LibraryImport(Library)]
    public static partial void pw_stream_destroy(nint stream);
}
