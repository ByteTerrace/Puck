using System.Security.Cryptography;

using Puck.Abstractions.Machines;
using Puck.Attestation;
using Xunit;

namespace Puck.World.Protocol.Tests;

/// <summary>The blob-store wire shapes, the peer downstream reply grammar, and the federation identity door all
/// hold no <c>Puck.World.Server</c> reference — this suite proves each round-trips from this project alone.</summary>
public sealed class AuthorityWireCodecLawTests {
    private static byte[] WriteResultSync(WorldSubmissionResult result) {
        using var stream = new MemoryStream();

        WorldPeerWireFormat.WriteResultAsync(
            stream: stream,
            result: result,
            ct: CancellationToken.None
        ).GetAwaiter().GetResult();

        return stream.ToArray();
    }

    [Fact]
    public void AReplayCodecExceptionCarriesItsMessageAndStandsApartFromInvalidOperationException() {
        var exception = new WorldReplayCodecException(message: "an authority-entry kind the tape codec cannot represent");

        Assert.Equal(
            "an authority-entry kind the tape codec cannot represent",
            exception.Message
        );
        Assert.IsNotType<InvalidOperationException>(@object: exception);
    }
    [Fact]
    public void ATruncatedFrameNeverDecodes() {
        Assert.False(condition: WorldPeerWireFormat.TryDecodeDownstream(
            body: out _,
            frame: new byte[] { 1, 2 },
            kind: out _
        ));
    }
    [Fact]
    public async Task AVerifierWithNoMatchingTrustEntryRefuses() {
        var key = ECDsa.Create(curve: ECCurve.NamedCurves.nistP256);
        var oracle = new LocalKeySigningOracle(
            key: key,
            subject: "authority-a",
            validity: WorldAttestedAuthenticator.MaximumClaimAge
        );
        var prover = new WorldAttestedAuthenticator(oracle: oracle);
        var verifier = new WorldAttestedAuthenticator(trustEntries: () => []);

        var challenge = verifier.NewChallenge();
        var proof = prover.Prove(challenge: challenge);

        Assert.Null(await verifier.VerifyAsync(challenge, proof, TestContext.Current.CancellationToken));
    }
    [Fact]
    public async Task AnAttestedAuthenticatorProvesAndVerifiesAgainstItsOwnPinnedTrustEntry() {
        var key = ECDsa.Create(curve: ECCurve.NamedCurves.nistP256);
        var domain = KeyId.ComputeKeyHash(subjectPublicKeyInfo: key.ExportSubjectPublicKeyInfo());
        var oracle = new LocalKeySigningOracle(
            key: key,
            subject: "authority-a",
            validity: WorldAttestedAuthenticator.MaximumClaimAge
        );
        var entry = new WorldAdmissionEntry(
            Domain: domain,
            Subject: "authority-a",
            Mode: WorldAdmissionTrustMode.SignsDirectly,
            Algorithm: AttestationAlgorithms.EcdsaP256Sha256,
            PublicKey: Convert.ToBase64String(inArray: key.ExportSubjectPublicKeyInfo()),
            Grants: []
        );
        var prover = new WorldAttestedAuthenticator(oracle: oracle);
        var verifier = new WorldAttestedAuthenticator(trustEntries: () => [entry]);

        var challenge = verifier.NewChallenge();
        var proof = prover.Prove(challenge: challenge);

        var verified = await verifier.VerifyAsync(challenge, proof, TestContext.Current.CancellationToken);
        Assert.Equal("authority-a", verified?.Authority);
    }
    [Fact]
    public void DownstreamAckFrameRoundTripsThroughTheSharedResultGrammar() {
        var written = WriteResultSync(result: WorldSubmissionResult.Ack.Instance);

        Assert.True(condition: WorldPeerWireFormat.TryDecodeDownstream(
            body: out var body,
            frame: written,
            kind: out var kind
        ));
        Assert.Equal(
            actual: kind,
            expected: WorldPeerWireFormat.DownstreamKind.Ack
        );
        Assert.True(condition: WorldPeerWireFormat.TryReadResult(
            kind: kind,
            body: body.Span,
            result: out var decoded,
            reason: out var reason
        ));
        Assert.Equal(
            actual: reason,
            expected: string.Empty
        );
        Assert.IsType<WorldSubmissionResult.Ack>(@object: decoded);
    }
    [Fact]
    public void DownstreamSessionFrameRoundTripsItsReply() {
        var reply = new SessionReply(
            Accepted: true,
            AssignedIndex: 3,
            Reason: "seated",
            RosterEcho: string.Empty
        );
        var written = WriteResultSync(result: new WorldSubmissionResult.Session(Reply: reply));

        Assert.True(condition: WorldPeerWireFormat.TryDecodeDownstream(
            body: out var body,
            frame: written,
            kind: out var kind
        ));
        Assert.True(condition: WorldPeerWireFormat.TryReadResult(
            kind: kind,
            body: body.Span,
            result: out var decoded,
            reason: out _
        ));
        var session = Assert.IsType<WorldSubmissionResult.Session>(@object: decoded);

        Assert.Equal(
            (true, 3, "seated"),
            (session.Reply.Accepted, session.Reply.AssignedIndex, session.Reply.Reason)
        );
    }
    [Fact]
    public void MachineRepliesKeepTheirTypedValueOrExplainItsOmission() {
        using var small = System.Text.Json.JsonDocument.Parse("{\"count\":7}");
        using var large = System.Text.Json.JsonDocument.Parse("\"" + new string('x', 65_500) + "\"");
        foreach (var document in new[] { small, large }) {
            var result = new WorldSubmissionResult.MachineOperation(
                Result: new MachineOperationResult(MachineOperationStatus.Applied, document.RootElement, new string('r', 50)));
            var (kind, bytes) = WorldPeerWireFormat.EncodeResult(result);
            Assert.Equal(WorldPeerWireFormat.DownstreamKind.MachineOperationOutcome, kind);
            Assert.True(WorldPeerWireFormat.TryReadResult(kind, bytes, out var reply, out var reason), reason);
            var received = Assert.IsType<WorldSubmissionResult.MachineOperation>(reply).Result;
            Assert.Equal(MachineOperationStatus.Applied, received.Status);
            if (ReferenceEquals(document, large)) {
                Assert.Null(received.Value);
                Assert.Contains("omitted", received.Reason, StringComparison.Ordinal);
            } else {
                Assert.Equal(7, received.Value!.Value.GetProperty("count").GetInt32());
            }
            Assert.False(WorldPeerWireFormat.TryReadResult(kind, bytes.AsSpan(0, bytes.Length - 1), out _, out _));
            bytes[0] = byte.MaxValue;
            Assert.False(WorldPeerWireFormat.TryReadResult(kind, bytes, out _, out _));
        }
    }
    [Fact]
    public void JournalPageRoundTripsEveryEntryInAppendOrder() {
        IReadOnlyList<WorldAuthorityJournalEntry> entries = [
            new WorldAuthorityJournalEntry(
                Encoded: new byte[] { 1, 2, 3 },
                EngineTick: 1UL,
                Tick: 1UL
            ),
            new WorldAuthorityJournalEntry(
                Encoded: new byte[] { 4, 5 },
                EngineTick: 2UL,
                Tick: 2UL
            ),
        ];
        var encoded = WorldAuthorityStoreWireCodec.EncodeJournalSegment(entries: entries);

        Assert.True(
            condition: WorldAuthorityStoreWireCodec.TryDecodeJournalSegment(
                previousSequence: out _,
                previousHash: out _,
                bytes: encoded,
                entries: out var decoded,
                reason: out var reason
            ),
            userMessage: reason
        );
        Assert.Equal(
            2,
            decoded.Count
        );
        Assert.Equal(
            1UL,
            decoded[0].Tick
        );
        Assert.Equal(
            new byte[] { 1, 2, 3 },
            decoded[0].Encoded.ToArray()
        );
        Assert.Equal(
            2UL,
            decoded[1].Tick
        );
        Assert.Equal(
            new byte[] { 4, 5 },
            decoded[1].Encoded.ToArray()
        );
    }
    [Fact]
    public void JournalSegmentKeepsItsVersionFourLayoutAndRefusesTruncation() {
        var page = WorldAuthorityStoreWireCodec.EncodeJournalSegment([
            new WorldAuthorityJournalEntry(3, 5, WorldAuthorityJournalEntryKind.Crossing, new byte[] { 0x44, 0x55 }),
        ], previousSequence: 2, previousHash: "x");

        // PJNL, version, predecessor and optional pin, then one crossing with separate tick coordinates.
        Assert.Equal(Convert.FromHexString(
            "504A4E4C04000000020000000000000001010078010000000300000000000000050000000000000001020000004455"), page);
        Assert.True(WorldAuthorityStoreWireCodec.TryDecodeJournalSegment(page, out var entries, out var previous,
            out var hash, out var reason), reason);
        Assert.Equal(2, previous);
        Assert.Equal("x", hash);
        Assert.Equal(WorldAuthorityJournalEntryKind.Crossing, Assert.Single(entries).Kind);
        for (var n = 0; n < page.Length; n++) {
            Assert.False(WorldAuthorityStoreWireCodec.TryDecodeJournalSegment(page.AsSpan(0, n), out entries,
                out _, out _, out _));
            Assert.Empty(entries);
        }
        page[40] = byte.MaxValue;
        Assert.False(WorldAuthorityStoreWireCodec.TryDecodeJournalSegment(page, out _, out _, out _, out _));
    }
    [Fact]
    public void JournalPageRefusesAForeignMagic() {
        var corrupted = WorldAuthorityStoreWireCodec.EncodeJournalSegment(entries: [new WorldAuthorityJournalEntry(
            Encoded: new byte[] { 1 },
            EngineTick: 1UL,
            Tick: 1UL
        )]);

        corrupted[0] ^= 0xFF;
        Assert.False(condition: WorldAuthorityStoreWireCodec.TryDecodeJournalSegment(
                previousSequence: out _,
                previousHash: out _,
            bytes: corrupted,
            entries: out var entries,
            reason: out var refusal
        ));
        Assert.Empty(collection: entries);
        Assert.Contains(
            actualString: refusal,
            expectedSubstring: "journal magic"
        );
    }

    // Another version under the journal magic is refused by the version before the entry count is read.
    [Fact]
    public void JournalPageOfAnotherVersionRefusesByItsVersion() {
        var page = WorldAuthorityStoreWireCodec.EncodeJournalSegment(entries: [new WorldAuthorityJournalEntry(
            Encoded: new byte[] { 1 },
            EngineTick: 1UL,
            Tick: 1UL
        )]);

        page[4] ^= 0xFF;
        Assert.False(condition: WorldAuthorityStoreWireCodec.TryDecodeJournalSegment(
                previousSequence: out _,
                previousHash: out _,
            bytes: page,
            entries: out var entries,
            reason: out var refusal
        ));
        Assert.Empty(collection: entries);
        Assert.Contains(
            actualString: refusal,
            expectedSubstring: "journal version"
        );
    }
}
