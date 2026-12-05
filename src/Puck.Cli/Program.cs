using Puck.Cli;
using Puck.Confinement;

// An installed CLI registers as a holder of its version before it loads anything else, so pruning never removes it.
if (!InstallRegistration.TryRegisterProcess(refusal: out var refusal)) {
    Console.Error.WriteLine(value: refusal);
    return 2;
}
// Before any verb owns storage: reading the platform's allocator installs mimalloc for the process, as a World does, so an
// offline bake's freed workspace goes back to the machine through the memory account's returns (MemoryAccount
// .ReturnThreadMemory) rather than staying in the system heap's per-thread arenas, which the account cannot reach.
_ = Puck.Memory.Allocator.Current;
WorldsRoot.Start();
return await PuckRootCommand.InvokeAsync(args: args);
