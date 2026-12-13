using Puck.Abstractions.Waiting;
using Puck.Confinement;

namespace Puck.Storage;

/// <summary>Local blob storage through pinned, no-follow directory capabilities. Conditional writes hold a
/// cross-process directory lock and publish a flushed temporary file by atomic replacement. Local roots must
/// remain host-owned; this is not a sandbox for native code running as that host identity.</summary>
internal sealed class DirectoryObjectBlobStoreBackend : IObjectBlobStoreBackend {
    private const string LockName = ".puck-lock";

    // How long a storage call waits for another process's hold on the directory lock: a wait budget awaiting measurement
    // of the longest conditional write a holder makes.
    private static readonly TimeSpan LockWait = TimeSpan.FromSeconds(seconds: 5);
    private static readonly WaitReason LockReason = new(Subsystem: "storage", WaitsFor: "another holder's directory lock");

    // Takes the directory's lock through the wait door: a lock another process may hold, polled until LockWait passes.
    // A storage call is a synchronous door (it completes or throws), so the deadline is synchronous; cancellation is read
    // before each try.
    private static FileStream Lock(ConfinedDirectory directory, CancellationToken cancellationToken) =>
        (HostWaits.Lock(
            deadline: WaitDeadline.Synchronous(budget: LockWait),
            open: () => {
                cancellationToken.ThrowIfCancellationRequested();

                return directory.TryAcquireLock(name: LockName);
            },
            reason: in LockReason
        ) ?? throw new IOException(message: $"'{LockName}' stayed locked by another holder for {LockWait.TotalSeconds:0.#} s."));

    /// <summary>Gets the one backend every directory target shares; it holds no state.</summary>
    internal static DirectoryObjectBlobStoreBackend Instance { get; } = new();

    private static ObjectBlobContent? Read(ConfinedDirectory directory, string name, int maximum) {
        using var stream = directory.OpenFile(name);

        if (stream is null) { return null; }
        var bytes = (FileContent.ReadAtMost(maximumBytes: maximum, stream: stream) ?? throw OverBudget(maximum: maximum));

        return new(
            Content: bytes,
            VersionToken: Token(content: bytes)
        );
    }
    private static IOException OverBudget(int maximum) => new(message: $"Storage blob exceeds its {maximum}-byte budget.");
    private static (string Parent, string Name) Resolve(DirectoryObjectStorageTarget target, ObjectBlobAddress address) {
        var segments = ObjectBlobAddressPath.GetKeySegments(address: address);
        var path = Path.Combine(
            path1: target.RootPath,
            path2: address.ObjectId.ToString(),
            path3: Path.Combine(segments)
        );

        return (Path.GetDirectoryName(path: path)!, segments[^1]);
    }
    private static string Token(ReadOnlySpan<byte> content) => Puck.Abstractions.ContentDigest.HexOf(content: content);

    public ValueTask<bool> DeleteAsync(ObjectStorageTarget target, ObjectBlobAddress address, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var local = ObjectStorageTarget.Require<DirectoryObjectStorageTarget>(target, "a directory target");
        var (parent, name) = Resolve(local, address);
        using var directory = ConfinedDirectory.Open(parent, create: false);
        if (directory is null) { return ValueTask.FromResult(false); }
        using var gate = Lock(cancellationToken: cancellationToken, directory: directory);
        return ValueTask.FromResult(directory.DeleteFile(name));
    }
    private static void Walk(ConfinedDirectory directory, string path, string prefix, List<string> keys, ref int remaining,
        CancellationToken cancellationToken) {
        foreach (var entry in directory.Entries()) {
            var name = entry.Name;

            cancellationToken.ThrowIfCancellationRequested();
            if (--remaining < 0) { throw new IOException(message: "Storage listing exceeds its entry budget."); }
            if (name.StartsWith(
                comparisonType: StringComparison.OrdinalIgnoreCase,
                value: ".puck-"
            )) { continue; }
            var key = (path + name);

            _ = ObjectBlobAddressPath.GetNormalizedKey(address: new(
                Key: key,
                ObjectId: Guid.Empty
            ));
            // A link is opened as a directory so that the open refuses it, as it refuses a linked file below.
            if (entry.Kind is ConfinedEntryKind.Directory or ConfinedEntryKind.Link) {
                var subdirectory = key + "/";
                if (!prefix.StartsWith(subdirectory, StringComparison.Ordinal) &&
                    !subdirectory.StartsWith(prefix, StringComparison.Ordinal)) { continue; }
                using var child = directory.Child(name: name);

                if (child is not null) {
                    Walk(
                    cancellationToken: cancellationToken,
                    directory: child,
                    keys: keys,
                    path: subdirectory,
                    prefix: prefix,
                    remaining: ref remaining
                );
                }
            } else {
                using var file = directory.OpenFile(name);

                if (
                    (file is not null) &&
                    key.StartsWith(
                    comparisonType: StringComparison.Ordinal,
                    value: prefix
                )
                ) {
                    keys.Add(item: key);
                }
            }
        }
    }

    public ValueTask<IReadOnlyList<string>> ListAsync(ObjectStorageTarget target, Guid objectId, string keyPrefix,
        CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var local = ObjectStorageTarget.Require<DirectoryObjectStorageTarget>(
            description: "a directory target",
            target: target
        );
        var prefix = ObjectBlobAddressPath.GetNormalizedPrefix(keyPrefix: keyPrefix);
        using var directory = ConfinedDirectory.Open(
            Path.Combine(
                path1: local.RootPath,
                path2: objectId.ToString()
            ),
            create: false
        );
        var keys = new List<string>();
        var remaining = local.MaximumListEntries;

        if (directory is not null) {
            Walk(
            cancellationToken: cancellationToken,
            directory: directory,
            keys: keys,
            path: "",
            prefix: prefix,
            remaining: ref remaining
        );
        }
        return ValueTask.FromResult<IReadOnlyList<string>>(result: keys);
    }
    public ValueTask<ObjectBlobContent?> ReadAsync(ObjectStorageTarget target, ObjectBlobAddress address,
        CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var local = ObjectStorageTarget.Require<DirectoryObjectStorageTarget>(
            description: "a directory target",
            target: target
        );

        var (parent, name) = Resolve(
            address: address,
            target: local
        );
        using var directory = ConfinedDirectory.Open(
            parent,
            create: false
        );

        if (directory is null) { return ValueTask.FromResult<ObjectBlobContent?>(result: null); }
        using var gate = Lock(cancellationToken: cancellationToken, directory: directory);

        return ValueTask.FromResult(result: Read(
            directory,
            name,
            local.MaximumBlobBytes
        ));
    }
    public ValueTask<ObjectStorageAccess> ProbeAccessAsync(ObjectStorageTarget target, TimeSpan timeout, TimeProvider clock,
        CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        _ = ObjectStorageTarget.Require<DirectoryObjectStorageTarget>(
            description: "a directory target",
            target: target
        );

        return ValueTask.FromResult(result: new ObjectStorageAccess(
            Available: true,
            Detail: "a local directory needs no credential",
            ExpiresOn: null
        ));
    }
    public ValueTask<ObjectBlobWriteResult> WriteAsync(ObjectStorageTarget target, ObjectBlobAddress address,
        ReadOnlyMemory<byte> content, ObjectBlobWriteMode mode, string? ifMatchVersion = null,
        CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        var local = ObjectStorageTarget.Require<DirectoryObjectStorageTarget>(
            description: "a directory target",
            target: target
        );

        if (content.Length > local.MaximumBlobBytes) { throw OverBudget(maximum: local.MaximumBlobBytes); }
        if (!Enum.IsDefined(value: mode)) { throw new ArgumentOutOfRangeException(paramName: nameof(mode)); }
        var (parent, name) = Resolve(
            address: address,
            target: local
        );
        using var directory = ConfinedDirectory.Open(
            parent,
            create: true
        )!;
        using var gate = Lock(cancellationToken: cancellationToken, directory: directory);
        var current = Read(
            directory,
            name,
            local.MaximumBlobBytes
        );

        if (
            (mode == ObjectBlobWriteMode.CreateOnly) &&
            (current is not null)
        ) {
            return ValueTask.FromResult(result: new ObjectBlobWriteResult(
                false,
                false,
                current.Value.VersionToken
            ));
        }
        if (
            (ifMatchVersion is not null) &&
            (current?.VersionToken != ifMatchVersion)
        ) {
            return ValueTask.FromResult(result: new ObjectBlobWriteResult(
                false,
                true,
                current?.VersionToken
            ));
        }
        var bytes = content.ToArray();
        var temporary = $".puck-{Guid.NewGuid():N}.tmp";

        try {
            using (var stream = directory.OpenFile(
                temporary,
                create: true,
                exclusive: true,
                newFile: true
            )!) {
                stream.Write(buffer: bytes);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            directory.Publish(
                name: name,
                temporary: temporary
            );
        } finally { _ = directory.DeleteChild(name: temporary); }
        return ValueTask.FromResult(result: new ObjectBlobWriteResult(
            true,
            false,
            Token(content: bytes)
        ));
    }
}
