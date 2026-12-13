using Microsoft.CodeAnalysis;
using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>
/// Exercises <see cref="HashPurposeAnalyzer"/> over small compilations: a SHA-256 key outside the allowlisted sites and
/// a private FNV constant are refused, while a trust use (an HMAC, a signature's algorithm name), an allowlisted
/// assembly and a test assembly pass.
/// </summary>
public sealed class HashPurposeAnalyzerTests {
    private static AnalysisResult Run(string body, string assemblyName = Harness.DefaultAssemblyName) {
        var result = Harness.Analyze(
            analyzer: new HashPurposeAnalyzer(),
            compilation: Harness.Compile(
                assemblyName: assemblyName,
                sources: new SourceFile(
                    Name: "Subject.cs",
                    Text: ("namespace Subject.Assembly;\n\n" + body)
                )
            )
        );

        Assert.True(
            condition: result.CompilesCleanly,
            userMessage: result.CompilerErrorText
        );

        return result;
    }

    [Fact]
    public void ASha256CacheKeyIsRefused() {
        var result = Run(body: """
            public static class Subject {
                public static byte[] Key(byte[] content) => System.Security.Cryptography.SHA256.HashData(content);
            }

            """);

        Assert.Equal(actual: result.Ids, expected: ["HASH001"]);
        Assert.All(collection: result.Analyzer, action: static diagnostic => Assert.Equal(expected: DiagnosticSeverity.Info, actual: diagnostic.Severity));
    }
    [Fact]
    public void AnIncrementalSha256IsRefused() {
        var result = Run(body: """
            public static class Subject {
                public static System.Security.Cryptography.IncrementalHash Open() =>
                    System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            }

            """);

        Assert.Equal(actual: result.Ids, expected: ["HASH001"]);
        Assert.All(collection: result.Analyzer, action: static diagnostic => Assert.Equal(expected: DiagnosticSeverity.Info, actual: diagnostic.Severity));
    }
    [Fact]
    public void AnHmacAndASignatureAlgorithmNamePass() {
        var result = Run(body: """
            public static class Subject {
                public static byte[] Mac(byte[] key, byte[] content) => System.Security.Cryptography.HMACSHA256.HashData(key, content);
                public static System.Security.Cryptography.HashAlgorithmName Name => System.Security.Cryptography.HashAlgorithmName.SHA256;
            }

            """);

        Assert.Empty(collection: result.Ids);
    }
    [Fact]
    public void ATestAssemblyMaySha256() {
        var result = Run(
            assemblyName: "Subject.Assembly.Tests",
            body: """
                public static class Subject {
                    public static byte[] Key(byte[] content) => System.Security.Cryptography.SHA256.HashData(content);
                }

                """
        );

        Assert.Empty(collection: result.Ids);
    }
    [Fact]
    public void AnAllowlistedAssemblyMaySha256() {
        var result = Run(
            assemblyName: "Puck.Attestation",
            body: """
                public static class Subject {
                    public static byte[] Key(byte[] content) => System.Security.Cryptography.SHA256.HashData(content);
                }

                """
        );

        Assert.Empty(collection: result.Ids);
    }
    [Fact]
    public void APrivateFnvConstantIsRefused() {
        var result = Run(body: """
            public static class Subject {
                private const ulong Basis = 0xCBF29CE484222325UL;
                private const ulong Prime = 0x100000001B3UL;
            }

            """);

        Assert.Equal(actual: result.Ids, expected: ["HASH002", "HASH002"]);
        Assert.All(collection: result.Analyzer, action: static diagnostic => Assert.Equal(expected: DiagnosticSeverity.Info, actual: diagnostic.Severity));
    }
    [Fact]
    public void AnUnrelatedConstantPasses() {
        var result = Run(body: """
            public static class Subject {
                private const ulong Gamma = 0x9E3779B97F4A7C15UL;
            }

            """);

        Assert.Empty(collection: result.Ids);
    }
}
