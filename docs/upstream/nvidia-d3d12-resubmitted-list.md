# NVIDIA's Direct3D 12 driver stops the queue when a closed command list is submitted again

**What breaks.** A render node kept the closed compute lists of a view's shading and its filter and
submitted them again on later frames, without a reset, whenever the commands a frame asked for
compared equal to the ones a list held. With presentation unbounded, so the queue never idled, the
official world's `gallery-quick` route stopped within a few thousand frames. The frame thread waited
on a fence whose signal was on the queue and never completed. At the stall:

- The GPU was idle: 10 % utilization at its idle clock.
- No thread of the process was running, in the driver or out of it.
- The device reported no removal after 60 seconds, under a timeout-detection delay of 8 seconds.
- A fence signaled behind every `ExecuteCommandLists` read three or four executes behind the last
  one made. The first unfinished execute held resubmitted lists.

**Where.**

- **Seen on:** an RTX 4070 (Ada, AD104) under Direct3D 12, NVIDIA driver 621.47, Windows 11
  build 26300, with and without the debug layer. The debug layer reported nothing.
- **Not tried on:** any other card, driver or vendor.

**What was ruled out.**

- **The documented condition held.** Direct3D 12 allows a closed list to be executed again once its
  earlier executions have completed. A fence signaled behind every execute showed each list's last
  execution complete before the list reached the queue again, on every execute before each stall.
- **The lists held what a new recording would.** A hash of each bound pipeline state, root
  signature, root parameter index and descriptor table address never moved under a kept list.
  Recording a list again after any descriptor write to a set it bound changed nothing.
- **Nothing else held the queue.** The queue made no wait on a fence, and no tile mapping update was
  among its last 48 calls.
- **The same commands recorded every frame run clean.** Resetting, recording and closing the same
  lists each frame ran 27,000 frames of the same route with no stall. So did keeping the lists and
  waiting for the queue to idle before each frame.

**Reproduction.** Not reduced. The stall was seen only in the engine: the official world at
2560×1440 with presentation unbounded, playing `gallery-quick`, on a build that kept the lists. No
standalone program shows it yet, so the fault is placed in the driver by elimination, not by proof.

**What Puck does about it.** No closed list is submitted again. An emission that has a list of its
own (`IRenderGraphPackageEmitter.EmitsApart`) records it every frame on a worker lane, which costs
about 60 microseconds for the 47 commands of a view's shading on the 4070. Nothing in the engine
holds a place for resubmission. Bringing it back needs a standalone reproduction that either shows
the driver at fault and a driver that passes it, or shows what the engine did wrong.

**Report:** Not filed yet: there is no reduction to file.
