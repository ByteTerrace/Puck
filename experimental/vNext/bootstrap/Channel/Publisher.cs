using System.Text;
using Puck.Crypto;
using Puck.Formats;

namespace Puck.Channel;

/// <summary>Groups release artifacts by role for publication in a manifest.</summary>
public sealed record Release(
    IReadOnlyList<(string Platform, byte[] Bytes)> Stubs,
    IReadOnlyList<(string Platform, byte[] Bytes)> Nodes,
    IReadOnlyList<(string Family, byte[] Bytes)> Worlds,
    IReadOnlyList<byte[]> Objects);

/// <summary>
/// Publishes releases to a channel by signing manifests, uploading missing objects, and advancing the head via compare-and-swap.
/// </summary>
/// <remarks>
/// Uses <c>If-Match</c> on the parent digest (or <c>If-None-Match: *</c> for sequence 1) with up to eight attempts. Rebuilds on HTTP 409 or 412 unless a 412 names the proposed head.
/// </remarks>
public sealed class Publisher(ChannelClient client, string channel, Certificate certificate, byte[] secret) {
    public Task<Manifest> PublishAsync(Release release, CancellationToken cancel = default) => PublishAsync(_ => Task.FromResult(release), cancel);

    /// <summary>Publishes the release produced by <paramref name="make"/> for each candidate parent manifest (<see langword="null"/> for sequence 1).</summary>
    public async Task<Manifest> PublishAsync(Func<Manifest?, Task<Release>> make, CancellationToken cancel = default) {
        for (var attempt = 1; attempt <= 8; attempt++) {
            var head = await client.SendAsync("GET", $"/c/{channel}/head", cancel: cancel);
            Manifest? parent = head.Status switch {
                200 => Manifest.Parse(head.Text),
                404 => null,
                _ => throw new InvalidOperationException($"`GET /c/{channel}/head` failed with `{head.Head.StartLine}`\n{head.Text}"),
            };
            var release = await make(parent);
            var manifest = Signatures.Sign(Compose(release, parent), certificate, secret);
            foreach (var bytes in Products(release).Append(Encoding.ASCII.GetBytes(certificate.Text))) {
                var name = Digest.Of(bytes);
                if ((await client.SendAsync("HEAD", $"/o/{name}", cancel: cancel)).Status == 404) {
                    var put = await client.SendAsync("PUT", $"/o/{name}", [("Content-Type", "application/octet-stream")], bytes, cancel);
                    Check(put.Status is 200 or 201, $"`PUT /o/{name}` failed with `{put.Head.StartLine}`\n{put.Text}");
                }
            }
            var condition = parent is null ? ("If-None-Match", "*") : ("If-Match", $"\"{parent.Name}\"");
            var swap = await client.SendAsync("PUT", $"/c/{channel}/head", [("Content-Type", "text/plain; charset=us-ascii"), condition], Encoding.ASCII.GetBytes(manifest.Text), cancel);
            if (swap.Status is 200 or 201 || (swap.Status == 412 && swap.ETag == $"\"{manifest.Name}\"")) {
                return manifest;
            }
            Check(swap.Status is 412 or 409, $"`PUT /c/{channel}/head` failed with `{swap.Head.StartLine}`\n{swap.Text}");
        }
        throw new InvalidOperationException($"Cannot publish to `{channel}` after eight head updates returned HTTP `409` or `412`");
    }

    /// <summary>Builds an unsigned canonical manifest for <paramref name="release"/> following <paramref name="parent"/> and re-parses it to enforce canonical form.</summary>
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
