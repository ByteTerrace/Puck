using System.CommandLine;
using Puck.Launcher.Release;

namespace Puck.Cli.Channel;

/// <summary><c>puck channel key</c>: reads the fingerprint of the root key that signs a channel from where the key is kept,
/// so a person can compare it with the one the installers carry. It creates, changes and prints no private key.</summary>
public static class ChannelKeyCommand {
    private const string Verb = "channel key";

    /// <summary>Creates the <c>channel key</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var host = new Option<string?>(name: "--host") { Description = "The installed channel host whose key custody holds the key (a deployment provider's, such as azure). Absent without --signing-key, the single installed host." };
        var key = new Option<string?>(name: "--signing-key") { Description = "A PKCS#8 root key file of your own, such as a test channel's." };
        var command = new Command(description: "Read the fingerprint of a channel's root key from where the key is kept, and compare it with the official one the installers carry.", name: "key") { host, key };

        command.Detail(detail: $"""
            Prints the fingerprint and the public key, never the private one, and changes nothing: a key that does not exist
            is reported, not created. It then says whether the key is the official one that
            {OfficialRelease.RepositoryPath} holds. To confirm that file, compare the two and write who read the
            fingerprint, where and when into its "confirmed"; until then no official release is published.

            Exit codes: 0 the key was read; 1 the host refused or holds no such key; 2 a usage error.
            """);
        command.SetAction(action: async (parse, cancellationToken) => {
            ReleaseChannelHost selected;

            try {
                var file = parse.GetValue(option: key);

                selected = ReleaseChannelHost.Open(directory: ((file is null) ? null : Environment.CurrentDirectory), keyFile: file, name: parse.GetValue(option: host));
            } catch (InvalidOperationException exception) {
                return CliExit.Refuse(verb: Verb, what: "--host", why: exception.Message);
            }
            try {
                using var root = await selected.LoadSigningKeyAsync(cancellationToken: cancellationToken, create: false).ConfigureAwait(continueOnCapturedContext: false);
                var anchor = ReleaseSigner.AnchorOf(root: root);
                var official = OfficialRelease.Current;

                Console.Out.WriteLine(value: $"fingerprint {anchor.Domain}");
                Console.Out.WriteLine(value: $"public key  {anchor.PublicKeySubjectPublicKeyInfoBase64} ({anchor.Algorithm})");
                Console.Out.WriteLine(value: ((anchor.Domain != official.TrustAnchor.Domain)
                    ? $"This is not the official key {official.TrustAnchor.Domain} in {OfficialRelease.RepositoryPath}."
                    : (official.IsConfirmed
                        ? $"This is the key {OfficialRelease.RepositoryPath} holds, confirmed: {official.Confirmed}."
                        : $"This is the key {OfficialRelease.RepositoryPath} holds, which nobody has confirmed yet: write who read this fingerprint, where and when into its \"confirmed\".")));
                return CliExit.Success;
            } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Security.Cryptography.CryptographicException) {
                Console.Error.WriteLine(value: $"puck {Verb}: {exception.Message}");
                return CliExit.Failed;
            }
        });
        return command;
    }
}
