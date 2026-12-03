namespace Puck.Cli.Azure;

/// <summary>Where a deployment leaves what it produces and where it reads its sources, all below the checkout and none
/// below the working directory. A stage that writes a file another stage, a workflow step or a child process reads names
/// it here once, so a verb run from a subdirectory writes where every other stage looks.</summary>
internal static class AzurePaths {
    /// <summary>Gets the compiled bundle directory, the default output of <c>build</c> and input of <c>publish-static</c>.</summary>
    public static string Bundle => RepositoryPaths.Artifact(relativePath: "azure");
    /// <summary>Gets the default output directory of <c>build-infrastructure</c>.</summary>
    public static string InfrastructureOutput => RepositoryPaths.Artifact(relativePath: "infrastructure");
    /// <summary>Gets the default output directory of <c>prepare-world-release</c>.</summary>
    public static string WorldReleaseOutput => RepositoryPaths.Artifact(relativePath: "world-release");
    /// <summary>Gets the deployment's outputs, which every later stage reads.</summary>
    public static string Outputs => RepositoryPaths.Artifact(relativePath: "production-outputs.json");
    /// <summary>Gets the compiled platform template.</summary>
    public static string ProductionInfrastructure => RepositoryPaths.Artifact(relativePath: "production-infrastructure.json");
    /// <summary>Gets the compiled platform parameters, from which resource names are read.</summary>
    public static string ProductionParameters => RepositoryPaths.Artifact(relativePath: "production-parameters.json");
    /// <summary>Gets the compiled world compute template.</summary>
    public static string ProductionWorldCompute => RepositoryPaths.Artifact(relativePath: "production-world-compute.json");
    /// <summary>Gets the what-if plan of the platform deployment.</summary>
    public static string ProductionPlan => RepositoryPaths.Artifact(relativePath: "production-plan.json");
    /// <summary>Gets the application configuration imported into the configuration store.</summary>
    public static string ProductionConfiguration => RepositoryPaths.Artifact(relativePath: "production-configuration.json");
    /// <summary>Gets the commit and run of the release a deploy job is applying.</summary>
    public static string ReleaseSource => RepositoryPaths.Artifact(relativePath: "release-source.json");
    /// <summary>Gets the digest of the actors image the release rolls out.</summary>
    public static string ActorsDigest => RepositoryPaths.Artifact(relativePath: "web-actors.digest");
    /// <summary>Gets the revision and image the actors app ran before the release.</summary>
    public static string PreviousActorRelease => RepositoryPaths.Artifact(relativePath: "previous-actor-release.json");
    /// <summary>Gets the saved Functions deployment-endpoint access: the request to restore it.</summary>
    public static string FunctionsScmAccess => RepositoryPaths.Artifact(relativePath: "functions-scm-access.json");
    /// <summary>Gets the saved Functions deployment-endpoint restrictions, the body of the restoring request.</summary>
    public static string FunctionsScmRestore => RepositoryPaths.Artifact(relativePath: "functions-scm-restore.json");
    /// <summary>Gets the saved key-vault network rule the admitting run added.</summary>
    public static string KeyVaultAccess => RepositoryPaths.Artifact(relativePath: "key-vault-access.json");
    /// <summary>Gets the body of the Front Door rule-order request.</summary>
    public static string FrontDoorRuleOrder => RepositoryPaths.Artifact(relativePath: "front-door-rule-order.json");
    /// <summary>Gets the world platform's source parameters.</summary>
    public static string WorldPlatformSource => RepositoryPaths.Artifact(relativePath: "world-platform-source.json");
    /// <summary>Gets the world platform deployment's parameters.</summary>
    public static string WorldPlatformParameters => RepositoryPaths.Artifact(relativePath: "world-platform-parameters.json");
    /// <summary>Gets the world MCP policy's source parameters.</summary>
    public static string WorldMcpSource => RepositoryPaths.Artifact(relativePath: "world-mcp-source.json");
    /// <summary>Gets the world MCP deployment's parameters.</summary>
    public static string WorldMcpParameters => RepositoryPaths.Artifact(relativePath: "world-mcp-parameters.json");
    /// <summary>Gets the what-if plan of the world MCP deployment.</summary>
    public static string WorldMcpPlan => RepositoryPaths.Artifact(relativePath: "world-mcp-plan.json");
    /// <summary>Gets the directory the Template Spec patterns compile into.</summary>
    public static string TemplateSpecs => RepositoryPaths.Artifact(relativePath: "template-specs");
    /// <summary>Gets the world's transport public key.</summary>
    public static string WorldSiloPublicKey => RepositoryPaths.Artifact(relativePath: "world-silo.public-key");
    /// <summary>Gets the player sign-in configuration the deployment publishes.</summary>
    public static string WorldAuthentication => RepositoryPaths.Artifact(relativePath: "world-authentication.json");
    /// <summary>Gets the file the release preparation records the engine of the release it prepared in, which the
    /// production verification checks the running worker against.</summary>
    public static string WorldHostEngine => RepositoryPaths.Artifact(relativePath: "world-host.engine");
    /// <summary>Gets the server channel's tree as the deploy pushed it, signed: the host release a deployment installs.</summary>
    public static string HostReleaseTree => RepositoryPaths.Artifact(relativePath: "source/azure-server-channel");
    /// <summary>Gets the directory a world release qualification runs in.</summary>
    public static string WorldReleaseQualification => RepositoryPaths.Artifact(relativePath: "world-release-qualification");
    /// <summary>Gets the directory the engines a qualification installs live under.</summary>
    public static string WorldEngines => RepositoryPaths.Artifact(relativePath: "world-engines");
    /// <summary>Gets the directory qualification fixtures are built under.</summary>
    public static string WorldReleaseFixtures => RepositoryPaths.Artifact(relativePath: "world-release-fixtures");
    /// <summary>Gets the fresh directory the hosted silo smoke test runs in.</summary>
    public static string SiloSmoke => RepositoryPaths.Artifact(relativePath: "silo-smoke");

    /// <summary>Gets the Azure resource sources: the Bicep files, the Template Spec list and the module aliases.</summary>
    public static string Resources => RepositoryPaths.Resolve(relativePath: "src/Puck.Azure.Resources");
    /// <summary>Resolves a file of the Azure resource sources.</summary>
    /// <param name="name">The name below the resource sources, with <c>/</c> separators.</param>
    /// <returns>The absolute path.</returns>
    public static string Resource(string name) => Path.Combine(
        path1: Resources,
        path2: name
    );
}
