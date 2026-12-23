using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What the checker puts behind the name of a function that no source writes as it is.</summary>
public static class Suffixes {
    /// <summary>The version of a function that takes <c>float32</c>, for shaders.</summary>
    public const string Float = Function.Made + "float";
    /// <summary>The entry of a function that other worlds ask for, and the function that asks.</summary>
    public const string Asked = Function.Made + "asked", Ask = Function.Made + "ask";
    /// <summary>The blocks of tests, the copy of a call that a <c>workload</c> prices, and the block that a call hands over.</summary>
    public const string Every = Function.Made + "property", Example = Function.Made + "example", Usual = Function.Made + "workload", Copy = Function.Made + "call", Block = Function.Made + "block";
    /// <summary>The function that the others of its cycle call. The one without it is called from outside, and begins the counts.</summary>
    public const string Recursive = Function.Made + "recursive";
    /// <summary>The type of the state field of a script.</summary>
    public const string Script = Function.Made + "script";
    /// <summary>The number of a module that waits for seconds: the world fills it with its rate.</summary>
    public const string Rate = Function.Made + "rate";
    /// <summary>Returns the name of a function in the source from that of either of the two that a recursive one becomes.</summary>
    public static string Written(string name) => name.EndsWith(Recursive, StringComparison.Ordinal) ? name[..^Recursive.Length] : name;
    /// <summary>Whether <paramref name="type"/> is that of the state field of a script.</summary>
    public static bool IsScript(Ty type) => type is Ty.Record r && r.Name.EndsWith(Script, StringComparison.Ordinal);
}

/// <summary>Byte offsets in the example runner’s buffer. Each line records its 1-based relative number before execution, and failed equalities can record two 128-bit operands.</summary>
public static class ExampleReport {
    public const int Line = 0, Type = 4, Left = 32, Right = 64, Lets = 128;
    /// <summary>Slot size in bytes, slot count for captured bindings and loop counters, and total report size in bytes.</summary>
    public const int Let = 64, MostLets = 7, Size = Lets + Let * MostLets;
}
