using System.Reflection;
using Puck.Physics;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// Every contact field that declares a method named for one of <see cref="IContactField"/>'s default-bodied members
/// implements that member: a query whose signature drifts from the interface's (a parameter added to the interface and
/// not to the field) still compiles, because the interface's default body declines, and the field's own query silently
/// stops answering.
/// </summary>
public sealed class ContactFieldImplementationLawTests {
    [Fact]
    public void EveryContactFieldMethodNamedForADefaultMemberImplementsIt() {
        var drifted = new List<string>();
        var assemblies = new[] { typeof(IContactField).Assembly, typeof(WorldServer).Assembly };

        foreach (var type in assemblies.SelectMany(selector: static assembly => assembly.GetTypes())) {
            if (type.IsInterface || !typeof(IContactField).IsAssignableFrom(c: type) || type.ContainsGenericParameters) {
                continue;
            }

            foreach (var contract in type.GetInterfaces().Where(predicate: static contract => typeof(IContactField).IsAssignableFrom(c: contract))) {
                var map = type.GetInterfaceMap(interfaceType: contract);

                for (var index = 0; (index < map.InterfaceMethods.Length); ++index) {
                    var member = map.InterfaceMethods[index];

                    if ((map.TargetMethods[index].DeclaringType != contract) || member.IsAbstract) {
                        continue;
                    }
                    if (DeclaresMethodNamed(name: member.Name, type: type)) {
                        drifted.Add(item: $"{type.FullName}.{member.Name} does not implement {contract.Name}.{member.Name}; the interface's default body answers instead");
                    }
                }
            }
        }

        Assert.True(condition: (drifted.Count == 0), userMessage: string.Join(separator: '\n', values: drifted));
    }

    private static bool DeclaresMethodNamed(string name, Type type) {
        for (var current = type; (current is not null) && (current != typeof(object)); current = current.BaseType) {
            if (current.GetMethods(bindingAttr: (BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)).Any(predicate: method => (method.Name == name))) {
                return true;
            }
        }

        return false;
    }
}
