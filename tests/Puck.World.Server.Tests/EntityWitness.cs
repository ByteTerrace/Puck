using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Puck.Physics.Motion;
using Puck.World.Protocol;

namespace Puck.World.Server.Tests;

/// <summary>Sets the members of <see cref="EntitySnapshot"/> that reflection finds on the delivered record, independently
/// of the wire declaration, so a member added to the record is covered the day it is added. Each member takes a value
/// no other member of its type takes, so two crossed members fail as surely as a dropped one. An unfamiliar type asks
/// for a witness instead of letting a law pass by comparing two defaults.</summary>
internal static class EntityWitness {
    public static readonly WorldPoseCarry Motion = new(
        Rotation: Quaternion.Normalize(value: new Quaternion(x: 0.1f, y: 0.2f, z: 0.3f, w: 0.9f)),
        Scale: 2f,
        Translation: new Vector3(x: 4f, y: -5f, z: 6f)
    );

    public static readonly MemberInfo[] Members = [.. typeof(EntitySnapshot)
        .GetMembers(BindingFlags.Public | BindingFlags.Instance).Where(static member => member is PropertyInfo or FieldInfo)];

    /// <summary>The members that lend a slice of their producer's scratch, which the producer's next snapshot overwrites.</summary>
    public static readonly MemberInfo[] Borrowed = [.. Members.Where(static member =>
        TypeOf(member) is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(ReadOnlyMemory<>))];

    private static Type TypeOf(MemberInfo member) => member is PropertyInfo property ? property.PropertyType : ((FieldInfo)member).FieldType;

    private static void Set(MemberInfo member, object entry, object? value) {
        if (member is PropertyInfo property) { property.SetValue(entry, value); }
        else { ((FieldInfo)member).SetValue(entry, value); }
    }

    private static object? Get(MemberInfo member, object entry) => member is PropertyInfo property ? property.GetValue(entry) : ((FieldInfo)member).GetValue(entry);

    /// <summary>Gets an entity with every member but <paramref name="omitted"/> set to its witness; that one keeps the
    /// value of <see langword="default"/>.</summary>
    public static EntitySnapshot Populated(string? omitted = null) {
        object entry = default(EntitySnapshot);
        for (var ordinal = 0; ordinal < Members.Length; ordinal++) {
            var member = Members[ordinal];
            if (member.Name != omitted) { Set(member, entry, Witness(member, ordinal + 1)); }
        }
        return (EntitySnapshot)entry;
    }

    /// <summary>Gets the populated entity with one borrowed member's slice reversed: a value of the same length that
    /// differs from its witness, as a producer's next snapshot writes into the same scratch.</summary>
    public static EntitySnapshot Reversed(MemberInfo borrowed) {
        object entry = Populated();
        var reverse = typeof(EntityWitness).GetMethod(nameof(ReverseSlice), BindingFlags.NonPublic | BindingFlags.Static)!
            .MakeGenericMethod(TypeOf(borrowed).GetGenericArguments()[0]);
        Set(borrowed, entry, reverse.Invoke(null, [Get(borrowed, entry)]));
        return (EntitySnapshot)entry;
    }

    private static ReadOnlyMemory<T> ReverseSlice<T>(ReadOnlyMemory<T> value) {
        var reversed = value.ToArray();
        Array.Reverse(reversed);
        return reversed;
    }

    private static object Witness(MemberInfo member, int k) {
        var type = TypeOf(member);
        return type switch {
            // The slot is fixed and every other integer (mount included) names a different one.
            _ when type == typeof(int) => member.Name == nameof(EntitySnapshot.Index) ? 7 : 20 + k,
            _ when type == typeof(byte) => (byte)(2 + k),
            // Past one byte, so a member that narrowed on the wire fails.
            _ when type == typeof(ushort) => (ushort)(300 + k),
            _ when type == typeof(float) => -0.25f - k,
            _ when type == typeof(bool) => true,
            _ when type == typeof(string) => $"placed/{k}",
            _ when type == typeof(Vector3) => new Vector3(1.5f + k, -2f, 3f),
            _ when type == typeof(Quaternion) => Quaternion.Normalize(new Quaternion(0.1f, 0.2f, 0.3f, k)),
            _ when type == typeof(BodyFacts) => BodyFacts.Grounded | BodyFacts.Carrying,
            _ when type == typeof(EntityContinuity) => new EntityContinuity(EntityContinuityKind.Carry, 0.5f, Motion),
            _ when type == typeof(ReadOnlyMemory<long>) => new ReadOnlyMemory<long>([long.MinValue, 17 + k]),
            _ when type == typeof(ReadOnlyMemory<short>) => new ReadOnlyMemory<short>([-1, (short)(300 + k)]),
            _ => throw new InvalidOperationException($"Supply a non-default witness for EntitySnapshot.{member.Name} ({type})."),
        };
    }

    /// <summary>Lends every borrowed member from one scratch array per member, as a producer does: <see cref="Lend"/>
    /// copies a row's slices into the scratch, and <see cref="Scribble"/> overwrites the scratch as the producer's next
    /// snapshot would, so a consumer that kept a slice without copying it holds junk.</summary>
    public sealed class Lender {
        private const int Capacity = 64;
        private readonly Dictionary<string, Array> m_scratch = [];

        public EntitySnapshot Lend(in EntitySnapshot row) {
            object entry = row;
            foreach (var member in Borrowed) {
                var element = TypeOf(member).GetGenericArguments()[0];
                var lend = typeof(Lender).GetMethod(nameof(LendSlice), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(element);
                Set(member, entry, lend.Invoke(null, [Get(member, entry), m_scratch, member.Name]));
            }
            return (EntitySnapshot)entry;
        }

        public void Scribble() {
            foreach (var scratch in m_scratch.Values) {
                typeof(Lender).GetMethod(nameof(ScribbleArray), BindingFlags.NonPublic | BindingFlags.Static)!
                    .MakeGenericMethod(scratch.GetType().GetElementType()!).Invoke(null, [scratch]);
            }
        }

        private static ReadOnlyMemory<T> LendSlice<T>(ReadOnlyMemory<T> value, Dictionary<string, Array> scratch, string key) where T : unmanaged {
            if (value.IsEmpty) { return value; }
            if (!scratch.TryGetValue(key, out var array)) { scratch[key] = array = new T[Capacity]; }
            var lent = (T[])array;
            value.Span.CopyTo(lent);
            return new ReadOnlyMemory<T>(lent, 0, value.Length);
        }

        private static void ScribbleArray<T>(T[] array) where T : unmanaged => MemoryMarshal.AsBytes(array.AsSpan()).Fill(0xA5);
    }
}
