# Puck.Analyzers

Puck.Analyzers provides the Roslyn analyzers used when building the repository.
It checks strict-enum usage, unmanaged function-pointer calls, environment
reads, any-address listeners, the GPU trait on test classes, references read
after their replacement, dropped rule outcomes, blocking waits outside the
wait door, CPU work beside the job pool, weak-table caches outside the
code-derived door, CLI paths into `artifacts/` outside their door, and
`InternalsVisibleTo` grants. It is a
compiler extension, not an engine runtime dependency or a published package.

## Usage

The shared [build properties](../../Directory.Build.props) attach the analyzer
to repository projects. The analyzer project itself is excluded to avoid a
build cycle. Its Roslyn dependency must remain compatible with the compiler
selected by the repository SDK; the project file documents that constraint.

The [CLI reference](../../docs/reference/cli.md) documents the related inspection tools.

ENV001 refuses any read of the process environment whose variable is not named,
with its reason and the assemblies that may read it, in `EnvironmentReadAllowlist`,
and any read whose name is not a compile-time constant. Test assemblies (those
referencing xUnit v3) and platform seams (`Puck.Platform`, `Puck.Platform.*`)
are exempt. Nothing in Puck is switched by an environment variable; the
[configuration guide](../../docs/contributing.md)
names what replaces one.

NET001 refuses a listener bound to every network interface in production code:
`IPAddress.Any`, `IPAddress.IPv6Any` or `IPAddress.IPv6None`, Kestrel's
`ListenAnyIP`, `TcpListener.Create` or a `TcpListener` or `UdpClient` built
from a port alone, an `IPAddress` or `IPEndPoint` built from address 0,
Orleans' `listenOnAnyHostAddress: true`, and any string literal spelling
`0.0.0.0`, `[::]`, or a URL whose host is the `*` or `+` wildcard. Test
assemblies are exempt. Such a listener raises a firewall prompt on every local
run. A listener takes its address from configuration and defaults to loopback.
Only the deployment sites in `AnyAddressBindAllowlist`, each named by assembly,
file and member with its reason, may name the any-address.

ART001 refuses, in the CLI's assemblies (`Puck.Cli` and every `Puck.Cli.*`),
a path into the repository's `artifacts/` directory spelled as a literal: a
string beginning `artifacts/` or `@artifacts/` (interpolated strings included)
or a bare `"artifacts"` argument of `Path.Combine` or `Path.Join`. Such a path
resolves against the working directory; every one goes through
the `Artifact` door of `build/RepositoryPaths.cs` (itself exempt), which
anchors it at the checkout root. Test assemblies are exempt.

HASH001 reports (as an advisory `Info` diagnostic) a SHA-256 computed outside
the sites `HashPurposeAllowlist` names (`SHA256.HashData`, `SHA256.Create` and
`IncrementalHash.CreateHash` over `HashAlgorithmName.SHA256`; an HMAC and a
signature's algorithm name are trust uses and pass, and a test assembly is not
inspected). A persisted identity, cache or content key is an
`IdentityKeyBuilder` key and a probe or replay hash a `ProbeHash`
([hash by purpose](../../docs/reference/maths.md)). HASH002
reports (as `Info`) a private FNV accumulator: the 64-bit FNV offset basis or
prime, the 32-bit offset basis, or a type named `Fnv1a…`.

GPU001 refuses a test class that reaches the host's GPU without
`[Trait("Category", "Gpu")]`, the trait a test run beside a GPU leg leaves out
with `--filter-not-trait Category=Gpu` and that runs the class in its suite's
one serial collection of
[device laws](../../docs/contributing.md). The ways onto the GPU carry
`[OpensGpuDevice]` (`build/OpensGpuDeviceAttribute.cs`, linked into every
project): the native device APIs and the test helpers that bring a device up.
Every member of a marked type is a way onto the GPU too. A helper that reaches
a marked member carries the mark and hands the obligation to its callers. A test
class takes the trait as xUnit gives it, from itself or a base type and never
from a type enclosing it, so a nested class that declares tests carries the
trait itself. The mark never stands in for the trait on what the runner calls
itself: a test class, a test method, or a test class's constructors and
lifecycle members. A test class built on a marked base type, or handed a class,
collection or assembly fixture that is marked or has a marked constructor or
lifecycle member, carries the trait. The rule runs only in assemblies that
reference xUnit v3. A device
reached through a composed host, or through a native entry point no mark names,
is outside what it sees.

INTEROP001 refuses a call through an unmanaged function pointer whose signature
mentions a type parameter anywhere but behind a pointer, because that call throws
`MarshalDirectiveException` at run time. The
[code conventions](../../docs/contributing.md)
state the rule.

STALE001 warns where a local or parameter of a `[Replaceable]` type (the state
arena, and the scratch and journal replaced with it) is read after a call that
can replace it, on a path of the method's control flow graph that writes no new
value to it: the reference names the old instance. A call replaces when its
member, or a member it overrides or implements, carries
`[Replaces(typeof(Root))]` (or `typeof(object)`, from an assembly that cannot
see the root), or when a method of the same compilation reaches such a call. A
variable handed to the call is the replacement and is exempt, and a test
assembly is not held to the rule. The marks are `build/ReplacementAttributes.cs`,
linked into every project like the GPU mark. STALE002 keeps them complete across
assemblies: a member that reaches a replacement and is reached by dispatch has
the mark on the member it overrides or implements, and a public member of a type
that hands out the root carries it. The roots are types, not instances: a call
that replaces a shadow server's arena counts against a capture of the live one.
A read that can only name an instance the call leaves alone is suppressed at the
read, with its reason.
STALE003 holds a method that assigns a field
a property serves (the live pointer, as `WorldServer.Arena` serves `m_arena`)
outside a constructor to the mark. A replacement reached through a delegate, an
event, reflection, a constructor or a framework interface, a capture held in
another object's field, and, across assemblies, a replacement reached through an
unmarked public member of a type that does not hand out the root, are outside
what the rule sees. Like every warning,
STALE001 fails the build under `TreatWarningsAsErrors`
([hazards](../../docs/contributing.md)).

OUTCOME001, OUTCOME002, and OUTCOME004 hold what the rule-fault types cannot
hold by their shape ([hazards](../../docs/contributing.md)).
OUTCOME001 refuses an expression statement or a discard of an `Outcome`,
`Resolved<T>`, `Verdict`, `RuleOutcome` or a wait's `WaitOutcome`, except in a `catch` that rethrows
and in the members `OutcomeDiscardAllowlist` names. OUTCOME002 refuses a
`TryFinite` or `TryNamed` whose bool is dropped, and a `Verdict` or
`FiringDecision` compared to one case other than `Faulted`. OUTCOME004 refuses
an `IRuleOperand` that resolves an address against the reader itself. The rules
read symbols, so they follow an alias or a method group; a bool held in a local
and never read is outside them. A test assembly (one that references xUnit v3)
is held to none of them.

DOOR001, DOOR002, DOOR003, DOOR004 and DOOR005 hold what the compiler cannot
about a state holder's two sides (`Versioned<T>`, `VersionedArray<T>`,
`VersionedRecord<T>` in `Puck.State`; a section is a type that implements
`IVersionedSection`). The compiler already refuses an assignment, a `ref` or an
`out` through a holder's read side. DOOR001 refuses a non-`readonly` struct
method invoked on a value reached through a readonly reference to holder state,
which the compiler would run on a copy. DOOR002 refuses the members that turn a
readonly reference into a writable one (`Unsafe.AsRef`,
`MemoryMarshal.GetReference`, `CreateSpan`, `GetArrayDataReference` and
`AsMemory`, `ImmutableCollectionsMarshal.AsArray` and `AsImmutableArray`)
outside the holder types when a type argument is a section or a type parameter
constrained to `IVersionedSection`. DOOR003 refuses a `VersionedRecord<T>`
section field that is not unmanaged, a `string`, a readonly struct of such
fields or an immutable array of them. DOOR004 refuses an instance field (including a property backing field) on a
`[SectionOwner]` type that is neither a holder, `SlotBinding`, nor labelled
`[NotSection]`. DOOR005 refuses a `ref` local, a `ref` field or a
`Span<T>` local initialised from a write side. Each rule reads one call or one
declaration. A project that cannot see the holder types, and a test assembly,
are held to none of them.

WAIT001 reports a thread that blocks outside the engine's one wait door,
`HostWaits` in `Puck.Abstractions`
([the job system reference](../../docs/reference/jobs.md)). It holds
a project that sets `<PuckWaitRule>true</PuckWaitRule>`, never a test assembly,
and fails that project's build under `TreatWarningsAsErrors`. It reads symbols:
a call, a method group or delegate conversion, or a property read of any
managed wait family (task waits and results, wait handles, slim events and
semaphores, `Monitor.Wait`, thread joins, sleeps and spins, blocking
collections) and of the lock-file polls beneath the door,
`ConfinedDirectory.AcquireLock`, `FileLock.Acquire` and `FileLockWait.Acquire`,
whose own bodies are the poll and pass. It reads the native wait entry points
too: Win32's `WaitForSingleObject(Ex)` and `WaitForMultipleObjects(Ex)` (a
P/Invoke declaration or a CsWin32 `Windows.Win32` member) and Vulkan's
`vkWaitForFences`, `vkWaitForPresentKHR`, `vkQueueWaitIdle`, `vkDeviceWaitIdle`,
`vkWaitSemaphores(KHR)` and `vkAcquireNextImageKHR`, declared or called through
a command table's function pointer. A member marked `[WaitBinding]`
(`build/WaitBindingAttribute.cs`, linked into every project like the GPU mark)
binds one for managed callers: the entry point passes inside it, and a call to
it is held as the entry point is. A call to `IWaitSlices.WaitSlice` is held the
same way. These pass inside the door, inside a type implementing `IWaitSlices`,
whose slices the door drives, and inside a binding. A call with a constant
zero timeout (a parameter named for a timeout, its milliseconds or its slice;
a Vulkan entry point's timeout argument) polls and passes; a task's `Result` or
`GetResult` passes inside a branch whose condition tests the same expression's
completion, after an earlier statement of an enclosing block that leaves
(returns, throws, continues, breaks) unless it is complete, and inside a
continuation passed to `ContinueWith` when it reads the continuation's
antecedent. A tool sets `<PuckWaitRule>tool</PuckWaitRule>`
instead (every `puck` verb assembly, `Puck.Mcp` and the Post batteries): it runs
no host loop, so its managed waits are a command line's own and pass, and only
its native waits are held. To list a project's sites without failing it, build
it with `-p:PuckWaitRule=true -p:TreatWarningsAsErrors=false
-p:CodeAnalysisTreatWarningsAsErrors=false`.

SCHED001 reports CPU work started or sized beside the engine's one job pool,
`JobPool` in `Puck.Hosting.Jobs`
([the job system](../../docs/reference/jobs.md#the-scheduler)).
It holds a project whose `PuckSchedulerRule` is `true`, which
`Directory.Build.props` sets for the runtime projects (those `PuckHotPathRule`
holds), never a test assembly, and fails that project's build under
`TreatWarningsAsErrors`. It reads symbols:
a call or a method group of
`Task.Run`, a task's `Start`, `TaskFactory.StartNew`, any `Parallel` member,
`ThreadPool.QueueUserWorkItem` and `UnsafeQueueUserWorkItem`, and the thread
door `HostThreads.Create` and `Start`; a `new Thread`; and a read of
`Environment.ProcessorCount`, from which a parallel loop or a private pool
sizes itself beside the pool's own count. These pass inside the pool's
namespace, inside `PoolFork` (whose fork falls back to the runtime's thread
pool for a thread no job pool runs) and `HostThreads`, and inside a member, a
local function or a lambda marked `[OffPool(reason)]`
(`build/OffPoolAttribute.cs`, linked into every project like the GPU mark),
the lambdas and local functions inside it included. The reasons
are `Io` (a wait on a file, a socket, a device or a process, which holds no
worker), `DedicatedThread` (audio, a machine's core, an input or socket loop),
`Tool` (a verb-driven tool or diagnostic no frame waits on) and
`MachineReading` (the processor count read to describe the machine, sizing
nothing). Listing a project's sites without failing it takes the same flags
as WAIT001 with `-p:PuckSchedulerRule=true`.

LOCK001 and LOCK002 report what a held lock does
([the analyzers](../../docs/reference/jobs.md#the-analyzers)). They hold a
project whose `PuckLockRule` is `true`, which `Directory.Build.props` sets for
the runtime projects, never a test assembly, and report once the compilation
is read (`CompilationEnd`), since a method's waits and locks are known only
from every method it calls. LOCK001 reports a `lock` statement whose body
blocks: a call WAIT001 reads as a wait, a member of `HostWaits` that waits,
or a call into the compilation's own methods that reaches one at any depth,
whose chain the message names. A wait that gives the lock back
(`Monitor.Wait`, `HostWaits.OnCondition`, `IdleOnCondition`,
`OnDelegatedWork`) passes, and so does a lock whose field or property is
marked `[HeldAcrossWaits(reason)]` (`build/HeldAcrossWaitsAttribute.cs`): one
that serialises a span of work that waits, where no thread the span waits on
takes it; a lock taken inside one is still judged. LOCK002 reports two locks,
each named by the field or property its statement locks, taken in both orders
directly or through calls, at each acquisition that closes the cycle. A call
into another assembly blocks only where it is a wait by name, a virtual call
is read as its declared target, a lambda's body as running elsewhere, and a
`Lock.EnterScope` scope is not seen. Listing a project's sites without
failing it takes the same flags as WAIT001 with `-p:PuckLockRule=true`.

HOT001 and HOT002 report allocations a runtime path makes on every call or every
pass of a loop, where the code's shape alone proves it. They hold a project
whose `PuckHotPathRule` is `true`, which `Directory.Build.props` sets for every
project under `src` except the tools (`Puck.Cli*`, `Puck.Mcp*`, the cartridge
forges and Post batteries), and never a test assembly. HOT001 reports a lambda
passed to `List<T>.Sort`, `Array.Sort` or `MemoryExtensions.Sort` that captures
a local, a parameter or `this`. A sort by precomputed keys
(`keys.Sort(items)`) or a struct `IComparer<T>` through `Span.Sort` takes its
place. HOT002 reports a string that is new on every pass of a loop body and is
used only as a lookup key or as one side of a string comparison. Such a string
is the `ToString` of a floating-point number, a decimal or a `Guid`, or an
interpolation formatted through the default handler whose text cannot be
empty. A spelling the runtime may cache (a small integer, a bool, an enum's
name, a field returned by `ToString`) never reports. Neither does a string under
a branch of the body, a `throw` or a `catch`, in an async method, or one that is
kept, written or returned. Listing a project's sites without failing it takes
the same flags as WAIT001 with `-p:PuckHotPathRule=true`.

HOT003 reports a LINQ materialisation (`ToArray`, `ToList`, `ToHashSet`,
`ToDictionary`, `ToLookup`, `Distinct`, `OrderBy`, `OrderByDescending`) that runs
on every call of a method reached every frame. HOT001 and HOT002 see one
statement; a materialisation inside a helper a frame calls is invisible to them,
so HOT003 starts from a mark: a method that runs every frame or tick carries
`[HotPath]` (`build/HotPathAttribute.cs`, linked into every project like the GPU
mark, matched by name). The rule follows the calls a marked method makes on every
call of it, to methods of the same compilation and through the calls those make,
and reports a materialisation on every call of any of them. A call or a
materialisation under a branch, a lambda, a `throw` or a `catch` is skipped
(a frame that does not take the branch makes no garbage), as is an async
method, and a virtual, interface or delegate call is not followed. The mark
states that the method is reached every frame, which nothing checks, so a method
reached on some frames carries none. A new frame or tick entry point is marked
when it is written.

CACHE001 refuses a field or auto-property whose type holds a raw
`ConditionalWeakTable`, anywhere in its type arguments, outside
`Puck.Abstractions.CodeDerivedTable`. A weak table of values derived by code
keeps serving the old code's values after a hot-reload update, and
`CodeDerivedTable` forgets them when `CodeRevision` moves
([edit to running](../../docs/contributing.md)).
A table whose values no code derives (an attachment a writer records,
per-object state a code update must not drop, a value whose identity live
state was built from) carries `[SideTable(reason)]`, from
`build/SideTableAttribute.cs`, linked into every project like the GPU mark. The
rule reads declarations, so a weak table held in a local is outside what it
sees, and a test assembly is not held to it.

CACHE002 refuses, in the same declarations, a `CodeDerivedTable` or
`ConditionalWeakTable` keyed by `Puck.World.WorldDefinition` outside
`WorldDocumentDerivedTable`. A raw table keyed by a document hides the parts its
derivation read from a product build that finds the value held, so the rebuilds
an install plans depend on which caller derived first; the door notes those
parts on every lookup. A table no product build reads, or whose values record
their own reads, carries `[SideTable(reason)]` too.

IVT001 refuses every `InternalsVisibleTo` grant except to the assembly's own
companion test assembly (`<AssemblyName>.Tests`). It reads the compiled
assembly's attributes, so it sees an `[assembly: InternalsVisibleTo(...)]`
written in source and a csproj `<InternalsVisibleTo>` item alike, which the SDK
generates into the same attribute. A member another production assembly needs
is public instead.

## Verification

The [analyzer tests](../../tests/Puck.Analyzers.Tests/README.md) compile source
fixtures in memory and inspect diagnostics. They exercise the
compiler integration separately from the production projects that load it.

## Documentation

📚 [Development](../../docs/contributing.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
