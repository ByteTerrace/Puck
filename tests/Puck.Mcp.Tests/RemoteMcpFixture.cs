using Puck.World.Testing;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Client;
using Puck.Commands;
using Puck.Hosting;
using Puck.Networking;
using Puck.Testing;
using Puck.World;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.Mcp.Tests;

internal sealed class RemoteMcpFixture : IAsyncDisposable {
    internal const string Audience = "https://mcp.example.test/mcp";
    internal const string Issuer = "https://issuer.example.test/tenant/v2.0";
    internal const string Tenant = "c75f3c9e-c844-4023-bfdf-81d996d67eb9";

    internal string CommandHelp = "read; set <value>; wait";

    internal int KeyReads;
    internal int MetadataReads;
    internal int Opened;
    internal bool UseRealWorldSession;
    internal WorldServer? RealWorldServer;
    /// <summary>Held while the real-world session's pump ticks <see cref="RealWorldServer"/>; a test reads the server
    /// under it.</summary>
    internal readonly Lock RealWorldGate = new();

    private bool m_appDisposed;
    private X509Certificate2? m_certificate;
    private TemporaryDirectory? m_certificateDirectory;
    private RealWorldHost? m_realWorldHost;

    internal readonly Channel<string> Entered = Channel.CreateUnbounded<string>();
    // The one clock every host deadline, idle sweep and token instant reads. It starts at the current whole second
    // only because the JWT handler judges a token's lifetime on system time, which no host clock can replace; after
    // that, only a law moves it.
    internal readonly VirtualClock Clock = new(start: DateTimeOffset.FromUnixTimeSeconds(seconds: DateTimeOffset.UtcNow.ToUnixTimeSeconds()));

    private readonly Lock m_changeGate = new();

    private int m_active;
    private int m_inFlight;

    private TaskCompletionSource m_changed = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly RSA m_key = RSA.Create(keySizeInBits: 2048);

    /// <summary>Gets how many Console sessions the gateway holds open.</summary>
    internal int Active => Volatile.Read(location: ref m_active);
    /// <summary>Gets how many requests are inside the gateway's pipeline, limiter leases included.</summary>
    internal int InFlight => Volatile.Read(location: ref m_inFlight);

    internal WebApplication App { get; private set; } = null!;

    internal RemoteMcpOptions Options { get; }

    internal RemoteMcpFixture() {
        Options = new() { AllowedSubjects = ["alice", "bob"], Audience = Audience, IdleTimeoutSeconds = 10, Issuer = Issuer, ListenUrl = "http://127.0.0.1:0", PublicUrl = Audience, Scope = "user_impersonation", Target = "row", TenantId = Tenant };
    }

    internal async Task<McpClient> ClientAsync(HttpClient http, string revision, CancellationToken token) => await McpClient.CreateAsync(
        new HttpClientTransport(
            new() {
                Endpoint = new(
                baseUri: http.BaseAddress!,
                relativeUri: "/mcp"
            ),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http
        ),
        // The revision is pinned, so the initialize fallback that the discover probe's timeout exists for is
        // refused anyway; the probe would only misreport a slow first request (a cold JIT, OIDC metadata, a TLS
        // handshake) as a handshake-only server. InitializationTimeout still bounds the connect.
        new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan, ProtocolVersion = revision },
        cancellationToken: token
    );

    private void ChangeActive(int by) {
        Interlocked.Add(
            location1: ref m_active,
            value: by
        );
        Pulse();
    }
    // Every event a law may wait on — a session opening or closing, a request leaving the pipeline — pulses one
    // signal, and each waiter re-reads its own condition on it.
    private void Pulse() {
        lock (m_changeGate) {
            m_changed.TrySetResult();
            m_changed = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }

    internal HttpClient Http(string? token = null) {
        var handler = new HttpClientHandler();

        if (m_certificate is not null) { handler.ServerCertificateCustomValidationCallback = (_, certificate, _, _) => (certificate?.GetCertHashString() == m_certificate.GetCertHashString()); }
        var http = new HttpClient(handler: handler) { BaseAddress = new Uri(uriString: App.Urls.Single()), Timeout = TimeSpan.FromSeconds(seconds: 15) };

        http.DefaultRequestHeaders.Host = "mcp.example.test";
        if (token is not null) {
            http.DefaultRequestHeaders.Authorization = new(
            parameter: token,
            scheme: "Bearer"
        );
        }
        return http;
    }
    internal async Task StartAsync(CancellationToken token, bool tls = false, bool entra = false, Action<WebApplicationBuilder>? configure = null, bool proxy = false, bool embedded = false) {
        var options = Options;

        if (tls) {
            var request = new CertificateRequest(
                "CN=127.0.0.1",
                m_key,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1
            );
            var names = new SubjectAlternativeNameBuilder(); names.AddIpAddress(ipAddress: IPAddress.Loopback);
            request.CertificateExtensions.Add(item: names.Build());
            m_certificate = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(minutes: -1),
                DateTimeOffset.UtcNow.AddHours(hours: 1)
            );
            m_certificateDirectory = new TemporaryDirectory(prefix: "puck-remote-mcp-certificate-");

            var certificatePath = m_certificateDirectory.PathOf(name: "certificate.pfx");

            await File.WriteAllBytesAsync(
                certificatePath,
                m_certificate.Export(contentType: X509ContentType.Pfx),
                token
            );
            options = options with { ListenUrl = "https://127.0.0.1:0", CertificatePath = certificatePath };
        }
        if (entra) { options = options with { SubjectClaim = "oid", AuthorizationScope = "api://test-api/user_impersonation" }; }
        if (proxy) { options = options with { TrustedProxy = new() { Audience = Audience, Issuer = Issuer, Subject = "front-door", SubjectClaim = "sub", TenantId = Tenant } }; }
        void Configure(WebApplicationBuilder builder) {
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<RemoteMcpHost>(implementationInstance: (UseRealWorldSession
                ? (m_realWorldHost ??= new RealWorldHost(owner: this))
                : new ProbeHost(owner: this)));
            configure?.Invoke(builder);
            builder.Services.AddSingleton<TimeProvider>(implementationInstance: Clock);
            builder.Services.AddSingleton<IStartupFilter>(implementationInstance: new RequestSignal(owner: this));
            builder.Services.Configure<JwtBearerOptions>(
                RemoteMcpServer.AuthenticationScheme,
                jwt => jwt.BackchannelHttpHandler = new IssuerHandler(owner: this)
            );
            if (proxy) {
                builder.Services.Configure<JwtBearerOptions>(
                RemoteMcpServer.ProxyAuthenticationScheme,
                jwt => jwt.BackchannelHttpHandler = new IssuerHandler(owner: this)
            );
            }
        }
        if (embedded) {
            var builder = WebApplication.CreateSlimBuilder();

            builder.WebHost.UseUrls("http://127.0.0.1:0");
            Configure(builder: builder);
            RemoteMcpServer.AddServices(
                builder.Services,
                options with { ListenUrl = null }
            );
            App = builder.Build();
            App.Run(handler: RemoteMcpServer.CreateRequestDelegate(services: App.Services));
        } else {
            App = RemoteMcpServer.Build(
            configureBuilder: Configure,
            options: options
        );
        }
        await App.StartAsync(cancellationToken: token);
    }
    internal async Task StopGatewayAsync(CancellationToken token) {
        if (
            (App is not null) &&
            !m_appDisposed
        ) { m_appDisposed = true; await App.StopAsync(cancellationToken: token); await App.DisposeAsync(); }
    }
    internal string Token(string subject = "alice", string? failure = null, int lifetimeSeconds = 300, string? audience = null, int ageSeconds = 120) {
        using var wrongKey = ((failure == "signature")
            ? RSA.Create(keySizeInBits: 2048)
            : null
        );
        var claims = new Dictionary<string, object> { ["sub"] = subject, ["scope"] = "user_impersonation", ["tid"] = Tenant };
        var now = Clock.GetUtcNow().UtcDateTime;

        if (failure == "entra") { claims.Remove(key: "scope"); claims["scp"] = "other user_impersonation"; claims["oid"] = subject; claims["sub"] = "pairwise-client-subject"; }
        if (failure is "scope" or "app-only") { claims.Remove(key: "scope"); claims["roles"] = new[] { "user_impersonation" }; }
        if (failure == "tenant") { claims["tid"] = "ddc729ed-3bb7-4e22-8b1b-f47d23a9d6ad"; }
        if (failure == "duplicate-subject") { claims["sub"] = new[] { "alice", "bob" }; }
        return new JsonWebTokenHandler().CreateToken(tokenDescriptor: new SecurityTokenDescriptor {
            Issuer = ((failure == "issuer")
            ? "https://wrong.example.test"
            : Issuer),
            Audience = (audience ?? ((failure == "audience")
            ? "https://management.azure.com/"
            : Audience)),
            IssuedAt = now.AddSeconds(value: -ageSeconds),
            NotBefore = ((failure == "future")
            ? now.AddMinutes(value: 1)
            : now.AddSeconds(value: -ageSeconds)),
            Expires = ((failure == "expired")
            ? now.AddMinutes(value: -1)
            : now.AddSeconds(value: lifetimeSeconds)),
            Claims = claims,
            SigningCredentials = new(
            new RsaSecurityKey(rsa: (wrongKey ?? m_key)) { KeyId = "test-key" },
            SecurityAlgorithms.RsaSha256
        ),
        });
    }
    /// <summary>Waits until exactly <paramref name="count"/> requests are inside the gateway's pipeline. A client reads
    /// a call's result from the event stream before the server's request leaves the pipeline, so a law that needs a
    /// limiter lease free waits here rather than on the result it already holds.</summary>
    /// <param name="count">The requests the law deliberately keeps in flight.</param>
    /// <param name="ct">The test's own cancellation.</param>
    /// <returns>The wait.</returns>
    internal Task WhenInFlightAsync(int count, CancellationToken ct) => WhenAsync(
        condition: () => (InFlight == count),
        ct: ct
    );
    /// <summary>Waits until <paramref name="condition"/> holds, re-reading it whenever a session opens or closes or a
    /// request leaves the gateway's pipeline.</summary>
    /// <param name="condition">The state the law waits for.</param>
    /// <param name="ct">The test's own cancellation.</param>
    /// <returns>The wait.</returns>
    internal async Task WhenAsync(Func<bool> condition, CancellationToken ct) {
        while (true) {
            Task changed;

            lock (m_changeGate) { changed = m_changed.Task; }
            if (condition()) { return; }
            await changed.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false);
        }
    }

    public async ValueTask DisposeAsync() {
        await StopGatewayAsync(token: CancellationToken.None);
        m_realWorldHost?.Dispose();
        m_key.Dispose();
        m_certificate?.Dispose();
        m_certificateDirectory?.Dispose();
    }

    private sealed class IssuerHandler(RemoteMcpFixture owner) : HttpMessageHandler {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) {
            object document;

            if (request.RequestUri!.AbsoluteUri == (Issuer + "/.well-known/openid-configuration")) {
                Interlocked.Increment(location: ref owner.MetadataReads);
                document = new { issuer = Issuer, jwks_uri = (Issuer + "/keys"), authorization_endpoint = (Issuer + "/authorize"), token_endpoint = (Issuer + "/token") };
            } else if (request.RequestUri.AbsoluteUri == (Issuer + "/keys")) {
                Interlocked.Increment(location: ref owner.KeyReads);
                var key = owner.m_key.ExportParameters(includePrivateParameters: false);

                document = new { keys = new[] { new { kty = "RSA", kid = "test-key", use = "sig", alg = "RS256", n = Base64UrlEncoder.Encode(inArray: key.Modulus!), e = Base64UrlEncoder.Encode(inArray: key.Exponent!) } } };
            } else { throw new InvalidOperationException(message: ("Unexpected OIDC backchannel URL: " + request.RequestUri)); }
            return Task.FromResult(result: new HttpResponseMessage(statusCode: HttpStatusCode.OK) {
                Content = new StringContent(
                content: JsonSerializer.Serialize(document),
                encoding: Encoding.UTF8,
                mediaType: "application/json"
            ),
            });
        }
    }
    private sealed class ProbeSession(RemoteMcpFixture owner) : IControlSession {
        private int m_disposed;
        private string m_value = "fresh";

        public void Dispose() {
            if (Interlocked.Exchange(
            location1: ref m_disposed,
            value: 1
        ) == 0) { owner.ChangeActive(by: -1); }
        }
        public async Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) {
            if (request.Command == "wait") {
                owner.Entered.Writer.TryWrite(item: "wait"); await Task.Delay(
                cancellationToken: cancellationToken,
                millisecondsDelay: Timeout.Infinite
            );
            }
            if (request.Command?.StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: "set "
            ) == true) { m_value = request.Command[4..]; }
            if (request.Operation == "capture") {
                return new(
                    request.Id,
                    "completed",
                    "frame",
                    Png: Convert.FromBase64String(s: "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j5p8AAAAASUVORK5CYII=")
                );
            }
            return new(
                request.Id,
                "completed",
                ((request.Command == "read")
                ? m_value
                : request.Command!)
            );
        }
    }
    private sealed class ProbeHost(RemoteMcpFixture owner) : RemoteMcpHost {
        public override ValueTask<IControlSession> AttachAsync(RemoteMcpCaller caller, CancellationToken cancellationToken) {
            Interlocked.Increment(location: ref owner.Opened);
            owner.ChangeActive(by: 1);
            return ValueTask.FromResult<IControlSession>(result: new ProbeSession(owner: owner));
        }
        public override ValueTask<ControlCapabilities> DescribeControlAsync(RemoteMcpCaller caller, CancellationToken cancellationToken) => ValueTask.FromResult(result: new ControlCapabilities(
            CommandHelp: owner.CommandHelp,
            SupportsCapture: true
        ));

        public override bool IsReady => true;
    }
    // Runs `puck_state_vector_write` against a real WorldServer's `world.state.cell.set` handler — the granted
    // and ungranted principals it maps callers to carry real WorldGrant rows, so a write's ultimate fate is
    // decided by WorldServer's own tick-boundary authorization, not by a session stub.
    private sealed class RealWorldHost : RemoteMcpHost, IDisposable {
        private const string EmbeddingRowName = "embedding";
        private const string SlotEmbeddingRowName = "slot_embedding";

        private readonly RemoteMcpFixture m_owner;
        private readonly WorldInstance m_instance;
        private readonly CancellationTokenSource m_pumpLifetime = new();
        private readonly Task m_pump;
        private readonly TextCommandSource m_source;
        private readonly TemporaryDirectory m_stateDirectory;
        private readonly Principal m_alice;
        private readonly Principal m_bob;

        internal RealWorldHost(RemoteMcpFixture owner) {
            m_owner = owner;

            var space = new StateSpace(dimensions: 8, model: "test-model", name: CellName.Parse(candidate: "lore"), revision: "1");
            var definition = Fixtures.WithPeerRoom(definition: Fixtures.BuildDocument() with { StateRaw = new WorldStateSection(
                Spaces: [space],
                World: [
                    new WorldStateRow(Capacity: 8, Kind: CellKind.Vector, Name: CellName.Parse(candidate: EmbeddingRowName), Space: "lore"),
                    new WorldStateRow(Kind: CellKind.Vector, Name: CellName.Parse(candidate: SlotEmbeddingRowName), Space: "lore"),
                ]
            ) });
            var population = new WorldPopulation(definition: definition);

            m_stateDirectory = new TemporaryDirectory(bestEffortDelete: true, prefix: "puck-remote-mcp-tests-");

            var profiles = new WorldOwnedWorlds(template: definition, directory: m_stateDirectory.RootPath, machineId: Guid.NewGuid());
            var machines = new WorldMachineHost(screens: definition.Screens, engines: []);
            var server = new WorldServer(definition: definition, population: population, profiles: profiles, envelope: new WorldRenderEnvelope(), machines: machines);

            // Both callers act as peers the server admitted, so the refusal bob meets is the grant gate's, not the
            // stale-session door's.
            m_alice = Fixtures.AdmitPeer(server: server);
            m_bob = Fixtures.AdmitPeer(server: server);
            GrantEdit(server: server, principal: m_alice, rowName: EmbeddingRowName);
            GrantEdit(server: server, principal: m_alice, rowName: SlotEmbeddingRowName);

            var link = new LoopbackTransport(server: server);

            m_instance = new WorldInstance(
                name: "remote-mcp-tests",
                origin: static () => "remote-mcp-tests",
                server: server,
                ownedMachines: machines,
                link: link,
                federation: new WorldFederationIdentity(Authenticator: new NullAuthenticator(), Subject: server.AuthorityIdentity),
                documentOrigin: new WorldFileOrigin(resolvedPath: "remote-mcp-tests")
            );

            var registry = new CommandRegistry(modules: [new WorldStateCommandModule(
                authority: new FixedAuthority(instance: m_instance),
                echoes: new WorldDeferredVerbEchoes()
            )]);

            m_source = new TextCommandSource(registry: registry);
            owner.RealWorldServer = server;
            m_pump = PumpAsync(server: server, token: m_pumpLifetime.Token);
        }

        // Enqueue only queues a line; nothing drains it without a caller that owns the frame boundary. A real host
        // drains its text source and ticks its server on its own pump, and this stands in for that pump: a mutation
        // verb answers with its settled receipt, which only a tick boundary delivers.
        private async Task PumpAsync(WorldServer server, CancellationToken token) {
            while (!token.IsCancellationRequested) {
                lock (m_owner.RealWorldGate) {
                    m_source.Collect();
                    server.Advance(stepTicks: 1);
                }

                try {
                    await Task.Delay(delay: TimeSpan.FromMilliseconds(value: 5), cancellationToken: token).ConfigureAwait(continueOnCapturedContext: false);
                } catch (OperationCanceledException) {
                    return;
                }
            }
        }


        private static void GrantEdit(WorldServer server, Principal principal, string rowName) {
            if (!WorldMutationKindCatalog.TryParseMask(mask: out var kindMask, text: "UpsertStateCell", unknown: out _)) {
                throw new InvalidOperationException(message: "UpsertStateCell is not a recognized mutation kind.");
            }

            server.Grant(actor: Principal.Console, grant: new WorldGrant(
                Budget: 16,
                Capability: WorldCapability.Mutate,
                Exclusive: false,
                KindMask: kindMask,
                Grantee: principal,
                Subject: GrantSubject.Section(section: WorldSection.State)
            ));
            server.Grant(actor: Principal.Console, grant: new WorldGrant(
                Capability: WorldCapability.Edit,
                Exclusive: false,
                Grantee: principal,
                Subject: GrantSubject.State(name: rowName)
            ));
        }

        public override ValueTask<IControlSession> AttachAsync(RemoteMcpCaller caller, CancellationToken cancellationToken) {
            Interlocked.Increment(location: ref m_owner.Opened);
            m_owner.ChangeActive(by: 1);

            var principal = ((string.Equals(a: caller.Subject, b: "alice", comparisonType: StringComparison.Ordinal)
                ? m_alice
                : m_bob
            ));
            var session = new ConsoleControlSession(
                source: m_source,
                capture: static _ => throw new NotSupportedException(message: "Capture is not exercised by the real-world session."),
                principal: principal
            );

            return ValueTask.FromResult<IControlSession>(result: new TrackedSession(inner: session, owner: m_owner));
        }
        public override ValueTask<ControlCapabilities> DescribeControlAsync(RemoteMcpCaller caller, CancellationToken cancellationToken) => ValueTask.FromResult(result: new ControlCapabilities(
            CommandHelp: m_owner.CommandHelp,
            SupportsCapture: false
        ));

        public override bool IsReady => true;

        public void Dispose() {
            m_pumpLifetime.Cancel();
            m_pump.Wait();
            m_pumpLifetime.Dispose();
            m_instance.Dispose();
            m_stateDirectory.Dispose();
        }
    }
    private sealed class TrackedSession(IControlSession inner, RemoteMcpFixture owner) : IControlSession {
        private int m_disposed;

        public Task<ControlResponse> ExecuteAsync(ControlRequest request, CancellationToken cancellationToken) => inner.ExecuteAsync(
            cancellationToken: cancellationToken,
            request: request
        );
        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_disposed, value: 1) == 0) {
                inner.Dispose();
                owner.ChangeActive(by: -1);
            }
        }
    }
    private sealed class NullAuthenticator : IAuthenticator {
        public int ChallengeBytes => 0;
        public bool IsConfigured => false;

        public byte[] NewChallenge() => [];
        public byte[] Prove(ReadOnlySpan<byte> challenge) => throw new NotSupportedException();
        public ValueTask<VerifiedPeerIdentity?> VerifyAsync(ReadOnlyMemory<byte> challenge, ReadOnlyMemory<byte> proof, CancellationToken ct) => new((VerifiedPeerIdentity?)null);
    }
    // Outermost in the pipeline, so a request has released every limiter lease it held before it signals.
    private sealed class RequestSignal(RemoteMcpFixture owner) : IStartupFilter {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => {
            app.Use(middleware: async (context, following) => {
                Interlocked.Increment(location: ref owner.m_inFlight);
                try { await following(context).ConfigureAwait(continueOnCapturedContext: false); } finally { Interlocked.Decrement(location: ref owner.m_inFlight); owner.Pulse(); }
            });
            next(app);
        };
    }
}
