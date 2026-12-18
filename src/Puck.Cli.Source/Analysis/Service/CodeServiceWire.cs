using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>What a client asks of the service: one answer, its status, or that it stop.</summary>
public sealed record CodeServiceRequest {
    public string? Reader { get; init; }
    public CodeQuery? Ask { get; init; }
    public bool Status { get; init; }
    public bool Stop { get; init; }
}
/// <summary>What the service sends back: any number of signs that it is working, then one of the others.</summary>
public sealed record CodeServiceReply {
    public CodeAnswer? Answer { get; init; }
    /// <summary>Gets why the answer needs a build the service will not run for this client.</summary>
    public string? NeedsBuild { get; init; }
    public CodeServiceStatus? Status { get; init; }
    public bool Working { get; init; }
}
/// <summary>What a running service says of itself.</summary>
/// <param name="ProcessId">Its process.</param>
/// <param name="Build">The CLI build it runs.</param>
/// <param name="Target">The solution it answers for.</param>
/// <param name="StartedUtc">When it started.</param>
/// <param name="IdleSeconds">How long ago its last question ended.</param>
/// <param name="Answered">The questions it has answered.</param>
/// <param name="Holding">What it holds ready.</param>
/// <param name="CompilingAhead">Whether it is still compiling what no question has needed yet.</param>
/// <param name="HeldMb">What its heap held when it was last quiet, in MiB.</param>
/// <param name="MemoryMb">The memory the process has from the machine, in MiB.</param>
/// <param name="PeakMb">Peak private commit as reported by the OS, in MiB.</param>
/// <param name="CommittedMb">Memory committed to managed heaps at the last collection, in MiB.</param>
/// <param name="LimitMb">What its process may hold between questions, in MiB, as the machine's free memory now has it.</param>
public sealed record CodeServiceStatus(int ProcessId, string Build, string Target, DateTimeOffset StartedUtc, int IdleSeconds, int Answered, CodeServiceHolding Holding, bool CompilingAhead, long HeldMb, long MemoryMb, long PeakMb, long CommittedMb, long LimitMb);
/// <summary>The process serving a checkout, as it names itself in the checkout's store. Where two builds of the CLI each
/// start one, the later is the checkout's and the earlier ends.</summary>
public sealed record CodeServiceRecord(int ProcessId, long StartTicks, string Pipe) {
    private const string Name = "service.json";

    /// <summary>A fresh value for each start. A confined session must be able to read this checkout's
    /// record, even when the machine lets it enumerate pipe names.</summary>
    public string Reader { get; init; } = Convert.ToHexStringLower(inArray: RandomNumberGenerator.GetBytes(count: 32));

    /// <summary>Reads the record, or <see langword="null"/> when there is none.</summary>
    public static CodeServiceRecord? Read(string store) {
        try {
            return JsonSerializer.Deserialize<CodeServiceRecord>(json: File.ReadAllText(path: Path.Combine(path1: store, path2: Name)));
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException)) {
            return null;
        }
    }
    /// <summary>Names this process in the store.</summary>
    public void Write(string store) {
        _ = Directory.CreateDirectory(path: store);
        AtomicFile.WriteAllText(contents: JsonSerializer.Serialize(value: this), path: Path.Combine(path1: store, path2: Name));
    }
    /// <summary>Removes the record while it still names this process.</summary>
    public void Remove(string store) {
        if (Read(store: store) == this) { _ = FileRemoval.TryDelete(path: Path.Combine(path1: store, path2: Name)); }
    }
}
/// <summary>The messages of one connection: a length, then that many bytes of JSON.</summary>
public static class CodeServiceWire {
    private const int Longest = ((256 * 1024) * 1024);

    /// <summary>Gets the identity of the running CLI build: the key it was published under, else the build itself.</summary>
    public static string Build => (CliRevision.ResolvedKey ?? typeof(CodeServiceWire).Module.ModuleVersionId.ToString(format: "N"));

    /// <summary>The pipe a build's service for a target listens on. A service of another build has another name, so no client
    /// ever speaks to one whose messages or answers may differ.</summary>
    public static string PipeOf(CodeTarget target, string build) =>
        $"puck-analysis-{Convert.ToHexStringLower(inArray: SHA256.HashData(source: Encoding.UTF8.GetBytes(s: $"{PuckPaths.Key(path: target.Path)}|{target.Configuration}|{build}")))[..32]}";
    /// <summary>Sends one message.</summary>
    public static async Task SendAsync<T>(Stream stream, T message, CancellationToken cancellationToken) {
        var body = JsonSerializer.SerializeToUtf8Bytes(value: message);
        var frame = new byte[(sizeof(int) + body.Length)];

        BinaryPrimitives.WriteInt32LittleEndian(destination: frame, value: body.Length);
        body.CopyTo(array: frame, index: sizeof(int));
        await stream.WriteAsync(buffer: frame, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        await stream.FlushAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Receives one message.</summary>
    /// <exception cref="EndOfStreamException">The other end closed the connection.</exception>
    /// <exception cref="InvalidDataException">The other end sent something else.</exception>
    public static async Task<T> ReceiveAsync<T>(Stream stream, CancellationToken cancellationToken) {
        var header = new byte[sizeof(int)];

        await stream.ReadExactlyAsync(buffer: header, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(source: header);

        if (length is <= 0 or > Longest) { throw new InvalidDataException(message: $"a message of {length} bytes"); }
        var body = new byte[length];

        await stream.ReadExactlyAsync(buffer: body, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        try {
            return (JsonSerializer.Deserialize<T>(utf8Json: body) ?? throw new InvalidDataException(message: "an empty message"));
        } catch (JsonException exception) {
            throw new InvalidDataException(innerException: exception, message: exception.Message);
        }
    }
}
