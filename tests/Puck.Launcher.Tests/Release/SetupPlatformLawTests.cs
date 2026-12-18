using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Versioning;
using Puck.Launcher.Setup;
using Xunit;

namespace Puck.Launcher.Tests.Release;

/// <summary>The installer is one program for every system. A method that names a Windows-only type cannot even be compiled on
/// Linux, where that type's assembly is not shipped, so only methods meant for Windows alone name one: uninstalling on a Steam
/// Deck once ended before it removed anything because the method that removes icons also named the registry.</summary>
public sealed class SetupPlatformLawTests {
    private static readonly Dictionary<short, OpCode> Codes = typeof(OpCodes).GetFields(bindingAttr: BindingFlags.Public | BindingFlags.Static).Select(selector: static field => (OpCode)field.GetValue(obj: null)!).ToDictionary(keySelector: static code => code.Value);

    // The members a method body names, read from its IL.
    private static IEnumerable<MemberInfo> Named(MethodBase method) {
        var il = (method.GetMethodBody()?.GetILAsByteArray() ?? []);

        for (var at = 0; (at < il.Length);) {
            var code = Codes[((il[at] == 0xFE) ? ((short)(0xFE00 | il[at + 1])) : il[at])];

            at += code.Size;
            var size = code.OperandType switch {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => (4 + (4 * BitConverter.ToInt32(startIndex: at, value: il))),
                _ => 4,
            };

            if (code.OperandType is OperandType.InlineMethod or OperandType.InlineField or OperandType.InlineType or OperandType.InlineTok) {
                MemberInfo? member = null;

                try {
                    member = method.Module.ResolveMember(metadataToken: BitConverter.ToInt32(startIndex: at, value: il), genericMethodArguments: (method.IsGenericMethod ? method.GetGenericArguments() : null), genericTypeArguments: (method.DeclaringType?.IsGenericType ?? false) ? method.DeclaringType.GetGenericArguments() : null);
                } catch (ArgumentException) { }
                if (member is not null) { yield return member; }
            }
            at += size;
        }
    }

    [Fact]
    public void OnlyAWindowsMethodNamesTheRegistry() {
        var flags = (BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        var methods = typeof(SetupShortcuts).Assembly.GetTypes().SelectMany(selector: type => type.GetMethods(bindingAttr: flags).Cast<MethodBase>().Concat(second: type.GetConstructors(bindingAttr: flags))).ToArray();
        var naming = methods.Where(predicate: static method => Named(method: method).Any(predicate: static member => (((member as Type) ?? member.DeclaringType)?.FullName?.StartsWith(comparisonType: StringComparison.Ordinal, value: "Microsoft.Win32.Registry") ?? false))).ToArray();

        Assert.NotEmpty(collection: naming);
        Assert.All(collection: naming, action: static method => Assert.True(
            condition: method.GetCustomAttributes<SupportedOSPlatformAttribute>().Any(predicate: static platform => platform.PlatformName.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: "windows")),
            userMessage: $"{method.DeclaringType!.Name}.{method.Name} names the registry and is not for Windows alone, so it cannot be compiled on Linux."));
    }
}
