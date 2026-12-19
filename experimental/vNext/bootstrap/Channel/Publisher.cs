using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>A release's products, by role (spec/release.md §1): the bytes the manifest will name.</summary>
public sealed record Release(
    IReadOnlyList<(string Platform, byte[] Bytes)> Stubs,
    IReadOnlyList<(string Platform, byte[] Bytes)> Nodes,
    IReadOnlyList<(string Family, byte[] Bytes)> Worlds,
    IReadOnlyList<byte[]> Objects);

/// <summary>
/// Publishes releases to a channel (spec/channel.md §3): composes the next manifest on the current head, signs it with
/// this machine's certificate, uploads every product the server lacks, then advances the head by compare-and-swap
/// (If-Match on the parent, If-None-Match: * for a channel's first). When another publisher got there first (412), it
/// recomposes on the new head and tries again.
/// </summary>
public sealed class Publisher(ChannelClient client, string channel, Certificate certificate, byte[] secret) {
    public Task<Manifest> PublishAsync(Release release, CancellationToken cancel = default) => PublishAsync(_ => Task.FromResult(release), cancel);

    /// <summary>Publishes what <paramref name="make"/> gives for the release after a parent (null: the channel's first), asked again for each new head.</summary>
    public async Task<Manifest> PublishAsync(Func<Manifest?, Task<Release>> make, CancellationToken cancel = default) {
        for (var attempt = 1; attempt <= 8; attempt++) {
            var head = await client.SendAsync("GET", $"/c/{channel}/head", cancel: cancel);
            Manifest? parent = head.Status switch {
                200 => Manifest.Parse(head.Text),
                404 => null,
                _ => throw new InvalidOperationException($"GET /c/{channel}/head answered {head.Head.StartLine}: {head.Text}"),
            };
            var release = await make(parent);
            var manifest = Signatures.Sign(Compose(release, parent), certificate, secret);
            foreach (var bytes in Products(release).Append(Encoding.ASCII.GetBytes(certificate.Text))) {
                var name = Digest.Of(bytes);
                if ((await client.SendAsync("HEAD", $"/o/{name}", cancel: cancel)).Status == 404) {
                    var put = await client.SendAsync("PUT", $"/o/{name}", [("Content-Type", "application/octet-stream")], bytes, cancel);
                    Check(put.Status is 200 or 201, $"PUT /o/{name} answered {put.Head.StartLine}: {put.Text}");
                }
            }
            var condition = parent is null ? ("If-None-Match", "*") : ("If-Match", $"\"{parent.Name}\"");
            var swap = await client.SendAsync("PUT", $"/c/{channel}/head", [("Content-Type", "text/plain; charset=us-ascii"), condition], Encoding.ASCII.GetBytes(manifest.Text), cancel);
            if (swap.Status is 200 or 201 || (swap.Status == 412 && swap.ETag == $"\"{manifest.Name}\"")) {
                return manifest;
            }
            Check(swap.Status is 412 or 409, $"PUT /c/{channel}/head answered {swap.Head.StartLine}: {swap.Text}");
        }
        throw new InvalidOperationException($"channel {channel}'s head kept moving; eight compare-and-swaps lost");
    }

    /// <summary>The manifest of <paramref name="release"/> after <paramref name="parent"/>, unsigned; parsed back, so the
    /// one reader (bootstrap/Formats/Release.cs) refuses anything not canonical.</summary>
    public Manifest Compose(Release release, Manifest? parent) {
        static Role R((string Key, byte[] Bytes) p) => new(p.Key, Digest.Of(p.Bytes), (ulong)p.Bytes.Length);
        var roles = release.Stubs.Concat(release.Nodes).Concat(release.Worlds).Select(p => Digest.Of(p.Bytes)).ToHashSet();
        var objects = release.Objects.Select(b => new Product(Digest.Of(b), (ulong)b.Length)).Where(p => !roles.Contains(p.Hash))
            .DistinctBy(p => p.Hash).OrderBy(p => p.Hash.ToString(), StringComparer.Ordinal).ToArray();
        var m = new Manifest(channel, parent is null ? 1 : parent.Sequence + 1, parent?.Name ?? Digest.Zero,
            release.Stubs.Select(R).OrderBy(r => r.Platform, StringComparer.Ordinal).ToArray(),
            release.Nodes.Select(R).OrderBy(r => r.Platform, StringComparer.Ordinal).ToArray(),
            release.Worlds.Select(R).OrderBy(r => r.Platform, StringComparer.Ordinal).ToArray(),
            objects, certificate.Name, P384Signature.PlaceholderHex);
        return Manifest.Parse(m.Text);
    }

    static IEnumerable<byte[]> Products(Release r) => r.Stubs.Select(p => p.Bytes).Concat(r.Nodes.Select(p => p.Bytes)).Concat(r.Worlds.Select(p => p.Bytes)).Concat(r.Objects);

    static void Check(bool ok, string what) {
        if (!ok) {
            throw new InvalidOperationException(what);
        }
    }
}
