using Puck.Attestation;
using Puck.Confinement;
using Puck.Launcher.Release;

namespace Puck.Launcher.Setup;

/// <summary>Decides whom a first install trusts. The official release is the one the installer knows on its own: its
/// address, over <c>https</c>, and its root key are built in. Any other channel is trusted only for the root key the person
/// names, and plain <c>http</c> only when they also say it is a test channel.</summary>
public static class SetupTrust {
    // A trust file is a few hundred bytes; anything far larger is not one.
    private const int MaximumBytes = (64 * 1024);

    /// <summary>Returns the subscription a first install writes.</summary>
    /// <param name="arguments">The command line.</param>
    /// <param name="official">The official release this installer carries.</param>
    /// <param name="cancellationToken">Cancels the fetch of a named channel's key.</param>
    /// <returns>The subscription, or why the channel is not trusted.</returns>
    public static async Task<(ChannelSubscription? Subscription, string? Refusal)> SubscribeAsync(SetupArguments arguments, OfficialRelease official, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: arguments);
        ArgumentNullException.ThrowIfNull(argument: official);
        var source = (arguments.Source?.TrimEnd(trimChar: '/') ?? official.Source);
        var channel = (arguments.Channel ?? official.Channel);
        var isOfficial = string.Equals(a: channel, b: official.Channel, comparisonType: StringComparison.OrdinalIgnoreCase);

        if (isOfficial) {
            if (!string.Equals(a: source, b: official.Source, comparisonType: StringComparison.Ordinal) &&
                !string.Equals(a: arguments.Trust, b: official.TrustAnchor.Domain, comparisonType: StringComparison.OrdinalIgnoreCase)) {
                return (null, $"'{official.Channel}' is the official channel's name, which another address may only carry under the official root key; name this channel with --channel");
            }
            if (arguments.Test) { return (null, "the official release is not a test channel; leave --test out"); }
            if (!Uri.TryCreate(result: out var address, uriKind: UriKind.Absolute, uriString: source) || (address.Scheme != Uri.UriSchemeHttps)) {
                return (null, $"the official release is only read over https, not from {source}");
            }
            if (!official.IsConfirmed) { return (null, "this installer was built before anybody confirmed the official root key, so it installs no official release; a test channel still installs with --test"); }
            return (((arguments.Trust is { } named) && !string.Equals(a: named, b: official.TrustAnchor.Domain, comparisonType: StringComparison.OrdinalIgnoreCase))
                ? (null, $"the official root key is {official.TrustAnchor.Domain}, not the {named} --trust names")
                : (new ChannelSubscription(Channel: official.Channel, Source: source, TrustAnchor: official.TrustAnchor), null));
        }
        if (arguments.Trust is not { } expected) {
            return (null, $"{source} is not the official release, so the installer does not know whom to trust there: name its root key's fingerprint with --trust (whoever runs the channel can read it with `puck channel key`)");
        }
        if (ChannelSubscription.IsPlainHttp(source: source) && !arguments.Test) {
            return (null, $"{source} is plain http, which anyone on the network can change; only a test channel may use it, and you say it is one with --test");
        }
        var (anchor, refusal) = await FetchAnchorAsync(cancellationToken: cancellationToken, channel: channel, source: source).ConfigureAwait(continueOnCapturedContext: false);

        if (anchor is null) { return (null, refusal); }
        return (string.Equals(a: expected, b: anchor.Domain, comparisonType: StringComparison.OrdinalIgnoreCase)
            ? (new ChannelSubscription(Channel: channel, Source: source, Test: arguments.Test, TrustAnchor: anchor), null)
            : (null, $"the channel's root key is {anchor.Domain}, not the {expected} --trust names; nothing was installed"));
    }

    // Reads <source>/<channel>/trust.json: it must parse, name a signing algorithm this verifier knows and carry the
    // fingerprint of its own key. Its caller compares that fingerprint with the one the person named.
    private static async Task<(ReleaseTrustAnchor? Anchor, string? Refusal)> FetchAnchorAsync(string source, string channel, CancellationToken cancellationToken) {
        var location = $"{source}/{channel}/{ChannelSubscription.TrustFileName}";
        byte[] bytes;

        try {
            if (ChannelSubscription.IsHttpSource(source: source)) {
                using var deadline = new Puck.Abstractions.OperationDeadline(caller: cancellationToken, timeProvider: TimeProvider.System, timeout: TimeSpan.FromSeconds(seconds: 30));
                using var response = await HttpReleaseSource.SharedClient.GetAsync(cancellationToken: deadline.Token, completionOption: HttpCompletionOption.ResponseHeadersRead, requestUri: location).ConfigureAwait(continueOnCapturedContext: false);

                if (!response.IsSuccessStatusCode) { return (null, $"{location} answered {((int)response.StatusCode)} {response.StatusCode}; is the channel published?"); }
                await using var body = await response.Content.ReadAsStreamAsync(cancellationToken: deadline.Token).ConfigureAwait(continueOnCapturedContext: false);

                bytes = (await FileContent.ReadAtMostAsync(cancellationToken: deadline.Token, maximumBytes: MaximumBytes, stream: body).ConfigureAwait(continueOnCapturedContext: false)
                    ?? throw new InvalidDataException(message: $"{location} is larger than a trust file."));
            } else {
                await using var file = File.OpenRead(path: location);

                bytes = (FileContent.ReadAtMost(maximumBytes: MaximumBytes, stream: file) ?? throw new InvalidDataException(message: $"{location} is larger than a trust file."));
            }
        } catch (Exception exception) when ((exception is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)) {
            return (null, $"the channel's root key could not be read from {location}: {exception.Message}");
        }

        if (ChannelSubscription.ParseAnchor(bytes: bytes) is not { } anchor) { return (null, $"{location} does not hold a trust anchor."); }
        if (!string.Equals(a: anchor.Algorithm, b: AttestationAlgorithms.EcdsaP256Sha256, comparisonType: StringComparison.Ordinal)) {
            return (null, $"{location} names the signing algorithm '{anchor.Algorithm}', which this installer does not verify.");
        }
        try {
            var fingerprint = KeyId.ForRoot(algorithm: anchor.Algorithm, subjectPublicKeyInfo: Convert.FromBase64String(s: anchor.PublicKeySubjectPublicKeyInfoBase64)).Domain;

            return (string.Equals(a: fingerprint, b: anchor.Domain, comparisonType: StringComparison.Ordinal)
                ? (anchor, null)
                : (null, $"{location} names fingerprint {anchor.Domain} for a key whose fingerprint is {fingerprint}."));
        } catch (FormatException exception) {
            return (null, $"{location} holds no readable key: {exception.Message}");
        }
    }
}
