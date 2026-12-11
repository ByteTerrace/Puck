# The .NET 11 JIT reports a GC pointer live in a callee-saved register across an inline P/Invoke

## What breaks

The .NET 11 JIT can emit GC info that reports a GC pointer live in a callee-saved register (`rbx`, `rsi`, `rdi`, `r12` to `r15`) at the return address of an inline P/Invoke. The runtime forbids that: a thread inside the call is walked from its `InlinedCallFrame`, whose callee-saved register locations are null. A collection that lands while the thread is in that native call ends the process with `Fatal error. Internal CLR error. (0x80131506)` and exit code `0xC0000005`, on whichever thread allocated, so the printed managed stack names an innocent allocator. A dump's native stack shows `coreclr!GcEnumObject` (inlined `PromoteCarefully`) under `GcScanRoots` and `StackWalkFrames`, reading address zero.

## Where

- The .NET 11 JIT, seen on SDK `11.0.100-rc.2.26504.105`, x64 Windows.
- The shape that triggers it is a CsWin32 COM call (`list->Method(...)`, whose inlined `this` is a byref) in an optimized loop under register pressure. The .NET 10 JIT compiles the same code correctly.

## Reproduction

Check a build's jitted code rather than waiting for the crash:

1. Capture a running `Puck.World` with `dotnet-dump collect --type Heap`.
2. Open the dump in a debugger engine with SOS (`dotnet-dump analyze` has no disassembler on Windows) and disassemble each jitted method with `!u -gcinfo <MethodDesc>`.
3. At each inline P/Invoke, find `mov byte ptr [rN+4],0` (the frame going preemptive) followed by `call`. A callee-saved register listed live at the instruction after that call is the defect.

## What Puck does about it

`DirectXCommandListRecorder.RecordBackBuffer` is the one method a debug-world run jits with that GC info, so it carries `[MethodImpl(MethodImplOptions.NoOptimization)]`. Remove the attribute only when the pinned SDK's JIT leaves no such site with it gone, checked by the procedure above.

## Report

Not filed, by the owner's choice. A report, if one is ever filed, goes to dotnet/runtime with the BCL-only reproduction.
