#nullable enable

namespace Puck;

/// <summary>
/// Marks a method that runs on every frame or every tick: an entry point of the work a steady frame repeats. HOT003
/// follows the calls the marked method makes on every call of it, through the calls those make in turn, and refuses a
/// LINQ materialisation (<c>ToArray</c>, <c>ToList</c>, <c>Distinct</c> and the like) made on every call of any of
/// them: a steady frame then allocates a buffer, a set or an iterator for nothing it keeps.
/// <para>
/// A mark states that the method is reached every frame, which no tool checks. A method reached only on some frames
/// carries none, and a call or a materialisation under a branch (an <c>if</c> or <c>?:</c> arm, a switch case, the
/// right side of <c>&amp;&amp;</c>, <c>||</c> or <c>??</c>), a lambda, a <c>throw</c> or a <c>catch</c> is never held to
/// the rule, since a frame that does not take the branch makes no garbage.
/// </para>
/// <para>
/// The type is <c>internal</c> and linked into every project as source (see <c>Directory.Build.props</c>): the analyzer
/// matches it by name.
/// </para>
/// </summary>
[AttributeUsage(validOn: AttributeTargets.Method, Inherited = false, AllowMultiple = false)]
internal sealed class HotPathAttribute : Attribute;
