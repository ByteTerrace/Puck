# sample.ps1 <program.exe> <arguments> -Out <file>: notes about every millisecond where each thread of the program is, and
# writes `exe <offset> <samples>` for places in the program and `out <address> <samples>` for all else, which is mostly
# threads that wait. hot.js reads it. The program runs slower meanwhile, so time it without this. Windows only.
param([Parameter(Mandatory)][string]$Program, [Parameter(Mandatory)][string]$Arguments, [Parameter(Mandatory)][string]$Out)
Add-Type -TypeDefinition @'
using System; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.InteropServices; using System.Threading;
public static class Sampler {
  [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint id);
  [DllImport("kernel32.dll")] static extern uint SuspendThread(IntPtr thread);
  [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
  [DllImport("kernel32.dll")] static extern bool GetThreadContext(IntPtr thread, IntPtr context);
  [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
  public static Dictionary<ulong, int> Hits = new Dictionary<ulong, int>();
  public static int Samples;
  public static void Run(Process p) {
    timeBeginPeriod(1);
    // A CONTEXT of x64 has 1,232 bytes and lies on 16; its flags are at 48 and rip at 248.
    IntPtr raw = Marshal.AllocHGlobal(1232 + 16), context = new IntPtr((raw.ToInt64() + 15) & ~15L);
    var threads = new Dictionary<int, IntPtr>();
    for (int n = 0; !p.HasExited; n++) {
      if (n % 50 == 0) {
        try {
          p.Refresh();
          foreach (ProcessThread t in p.Threads) {
            if (threads.ContainsKey(t.Id)) { continue; }
            IntPtr thread = OpenThread(0x4A, false, (uint)t.Id);
            if (thread != IntPtr.Zero) { threads[t.Id] = thread; }
          }
        } catch (InvalidOperationException) { } // It has ended meanwhile.
      }
      foreach (IntPtr thread in threads.Values) {
        if (SuspendThread(thread) == 0xFFFFFFFF) { continue; }
        Marshal.WriteInt32(context, 48, 0x100001);
        bool known = GetThreadContext(thread, context);
        ulong at = known ? (ulong)Marshal.ReadInt64(context, 248) : 0;
        ResumeThread(thread);
        if (!known) { continue; }
        int before; Hits.TryGetValue(at, out before); Hits[at] = before + 1; Samples++;
      }
      Thread.Sleep(1);
    }
    foreach (IntPtr thread in threads.Values) { CloseHandle(thread); }
    Marshal.FreeHGlobal(raw);
  }
}
'@
$run = Start-Process (Resolve-Path $Program) -ArgumentList $Arguments -NoNewWindow -PassThru -RedirectStandardOutput "$Out.said" -RedirectStandardError "$Out.told"
$null = $run.Handle; $first = [uint64]$run.MainModule.BaseAddress.ToInt64(); $size = $run.MainModule.ModuleMemorySize
[Sampler]::Run($run); $run.WaitForExit()
$lines = foreach ($one in [Sampler]::Hits.GetEnumerator()) {
  if ($one.Key -ge $first -and $one.Key -lt $first + $size) { 'exe {0:x} {1}' -f ($one.Key - $first), $one.Value } else { 'out {0:x} {1}' -f $one.Key, $one.Value }
}
[IO.File]::WriteAllLines([IO.Path]::GetFullPath($Out, $PWD.Path), [string[]]$lines); "exit $($run.ExitCode), $([Sampler]::Samples) samples"
