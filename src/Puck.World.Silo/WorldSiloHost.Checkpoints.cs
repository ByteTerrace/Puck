using Puck.World.Server;

namespace Puck.World.Silo;

public sealed partial class WorldSiloHost {
    // The longest a failed cadence checkpoint waits before its next attempt, in engine ticks.
    private const ulong CadenceBackoffCeilingTicks = (64UL * Puck.Maths.FixedTickConversion.TicksPerSecond);
    // How much journal a row may hold above its landed checkpoint before the cadence checkpoints it early. Recovery
    // replays that tail in one mailbox action, so these bound the replay as well as the store's tail.
    private const long JournalTailEntryLimit = 4096;
    private const long JournalTailByteLimit = JournalBacklogBytes;
    // Landed checkpoints in a row whose retention failed before persistence health names the failure.
    private const int RetentionFailureLimit = 3;

    // One row's consistent cut, taken under its authority gate: the image, the row tick it reflects, the journal
    // entries (and their bytes) this activation had admitted when it was taken, and the journal sequence its
    // publication covers once the preceding queue settles. The image is a detached copy, so it is encoded after the
    // gate is released.
    private sealed record RowImage(WorldAuthorityCheckpoint Checkpoint, ulong Tick, long Admitted, long AdmittedBytes, Task<long> Coverage);
    // One queued capture: its bytes, encoded off the tick thread from the cut's image, and what the cut covers.
    private sealed record RowCapture(Task<byte[]> Encoded, ulong Tick, long Admitted, long AdmittedBytes, Task<long> Coverage);

    /// <summary>Waits for the latest checkpoint upload queued for each active row at the next mailbox boundary.
    /// This includes cadence uploads and does not capture another image. Later captures belong to a later wait.</summary>
    /// <param name="ct">Cancels the wait without cancelling the uploads.</param>
    /// <returns>Whether every selected upload succeeded. A later successful checkpoint supersedes earlier failures.</returns>
    public async Task<bool> WaitForCheckpointUploadsAsync(CancellationToken ct) {
        var selected = new TaskCompletionSource<Task<WorldAuthorityStoreOutcome>[]>(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        Post(action: () => selected.TrySetResult(result: [.. m_rows.Values
            .Select(selector: static row => row.CheckpointUpload)
            .OfType<Task<WorldAuthorityStoreOutcome>>()]));
        var uploads = await selected.Task.WaitAsync(cancellationToken: ct).ConfigureAwait(continueOnCapturedContext: false);

        await ObservePersistenceAsync(operation: Task.WhenAll(tasks: uploads), ct: ct).ConfigureAwait(continueOnCapturedContext: false);
        return uploads.All(predicate: static upload => (upload.IsCompletedSuccessfully && upload.Result.Ok));
    }

    // Whether the landed checkpoint covers everything this row holds: it has not stepped past the checkpoint's tick
    // and its queue has taken no journal entry since the capture. Ticks and journal entries are how a row's world
    // state moves between checkpoints, so a frozen or held row is covered however long ago its checkpoint landed.
    // Host settings (rate, pause) carry no journal entry; the cadence recaptures them, which is why it never skips
    // a covered row.
    private static bool IsCovered(WorldInstance row, RowBookkeeping bookkeeping) => (
        (bookkeeping.LastCheckpointOrdinal >= 0) &&
        (row.CompletedTicks == bookkeeping.LastCheckpointTick) &&
        (Volatile.Read(location: ref bookkeeping.JournalAdmitted) == bookkeeping.CheckpointAdmitted)
    );
    // Runs on the tick thread. Records when a row first holds uncovered state, so checkpoint age is measured from
    // there and never from a checkpoint that still covers everything.
    private bool NoteCoverage(WorldInstance row, RowBookkeeping bookkeeping) {
        if (IsCovered(row: row, bookkeeping: bookkeeping)) {
            bookkeeping.UncoveredTimestamp = null;
            return true;
        }
        bookkeeping.UncoveredTimestamp ??= m_clock.GetTimestamp();
        return false;
    }
    // Runs once per master step: notes newly uncovered rows and asks for an early checkpoint of any row whose journal
    // tail above its landed checkpoint has outgrown the bound.
    private void ObserveCoverage() {
        foreach (var (name, bookkeeping) in m_rows) {
            if (
                bookkeeping.Initializing ||
                bookkeeping.Released ||
                !Instances.TryGet(
                    instance: out var row,
                    name: name
                ) ||
                (row is null) ||
                NoteCoverage(
                    bookkeeping: bookkeeping,
                    row: row
                ) ||
                bookkeeping.CadenceRequested
            ) {
                continue;
            }
            if (
                ((Volatile.Read(location: ref bookkeeping.JournalAdmitted) - bookkeeping.CheckpointAdmitted) > JournalTailEntryLimit) ||
                ((Volatile.Read(location: ref bookkeeping.JournalAdmittedBytes) - bookkeeping.CheckpointAdmittedBytes) > JournalTailByteLimit)
            ) {
                bookkeeping.CadenceRequested = true;
                m_hasCadenceRequests = true;
            }
        }
    }
    // Runs once per master step, after every row has stepped and been collected, so no row's tick is in flight. Every
    // requested row's landed upload is settled here, but at most one row is captured: the first row that can be, in
    // ordinal name order after the row the cadence captured last, wrapping. An armed cadence therefore captures its
    // rows over as many master steps as there are rows to capture, and no master step pays for every row's image.
    private void CaptureRowsArmedByCadence() {
        if (m_cadence.IsArmed) {
            foreach (var bookkeeping in m_rows.Values) {
                bookkeeping.CadenceRequested = true;
            }
            // The master alarm has been delivered. Each row now holds its own request until its upload lands.
            m_cadence.Clear();
            m_hasCadenceRequests = (m_rows.Count != 0);
        }
        if (!m_hasCadenceRequests) { return; }
        m_hasCadenceRequests = false;

        // The row this step captures: the first ready one after the cursor, else the first ready one at all.
        (string Name, RowBookkeeping Bookkeeping, WorldInstance Row)? next = null;
        (string Name, RowBookkeeping Bookkeeping, WorldInstance Row)? first = null;

        foreach (var (name, bookkeeping) in m_rows) {
            if (!bookkeeping.CadenceRequested) { continue; }
            if (bookkeeping.CadenceUpload is { } upload) {
                if (!upload.IsCompleted) { m_hasCadenceRequests = true; continue; }
                bookkeeping.CadenceUpload = null;
                var landed = (upload.IsCompletedSuccessfully
                    ? upload.Result
                    : WorldAuthorityStoreOutcome.Failed(detail: (upload.Exception?.GetBaseException().Message ?? "the upload was canceled"))
                );

                if (landed.Ok) {
                    CompleteCadence(bookkeeping: bookkeeping);
                    continue;
                }
                if (IsPermanentRefusal(kind: landed.Kind)) {
                    bookkeeping.CadenceRefusal = $"{landed.Kind}: {landed.Detail}";
                } else {
                    DeferCadence(bookkeeping: bookkeeping);
                }
            }
            if (bookkeeping.CadenceRefusal is not null) {
                // Nothing a retry can change; an explicit checkpoint that lands clears the refusal.
                CompleteCadence(bookkeeping: bookkeeping);
                continue;
            }
            m_hasCadenceRequests = true;
            if (
                bookkeeping.Initializing ||
                bookkeeping.Released ||
                bookkeeping.Publications.Blocked ||
                bookkeeping.CheckpointUpload is { IsCompleted: false } ||
                (m_masterElapsedEngineTicks < bookkeeping.CadenceRetryAfter) ||
                !Instances.TryGet(
                    instance: out var row,
                    name: name
                ) ||
                (row is not { AwaitingMirrors: false })
            ) {
                continue;
            }
            if ((string.CompareOrdinal(strA: name, strB: m_cadenceCursor) > 0) && ((next is not { } after) || (string.CompareOrdinal(strA: name, strB: after.Name) < 0))) {
                next = (name, bookkeeping, row);
            }
            if ((first is not { } lowest) || (string.CompareOrdinal(strA: name, strB: lowest.Name) < 0)) {
                first = (name, bookkeeping, row);
            }
        }
        if ((next ?? first) is not { } chosen) { return; }
        m_cadenceCursor = chosen.Name;
        if (!TryQueueCheckpoint(
            cancellationToken: CancellationToken.None,
            identity: chosen.Bookkeeping.Identity,
            outcome: out var outcome,
            reuseUnchanged: true,
            row: chosen.Row,
            upload: out _
        )) {
            if (!chosen.Bookkeeping.CadenceDeferred) {
                chosen.Bookkeeping.CheckpointDeferredCount++;
                chosen.Bookkeeping.CadenceDeferred = true;
            }
            chosen.Bookkeeping.LastCheckpointOutcome = outcome;
            DeferCadence(bookkeeping: chosen.Bookkeeping);
        }
    }
    private static void CompleteCadence(RowBookkeeping bookkeeping) {
        bookkeeping.CadenceRequested = false;
        bookkeeping.CadenceDeferred = false;
        bookkeeping.CadenceFailures = 0;
        bookkeeping.CadenceRetryAfter = 0;
    }
    // Exponential backoff on engine time, from one second to the ceiling. Checkpointing is operational, never
    // simulation state, so the schedule needs no jitter: one silo owns each row.
    private void DeferCadence(RowBookkeeping bookkeeping) {
        var delay = Puck.Maths.ExponentialBackoff.After(
            ceiling: CadenceBackoffCeilingTicks,
            failures: bookkeeping.CadenceFailures,
            first: Puck.Maths.FixedTickConversion.TicksPerSecond
        );

        bookkeeping.CadenceFailures++;
        bookkeeping.CadenceRetryAfter = (m_masterElapsedEngineTicks + delay);
    }
    // A refusal the same activation can never overcome by retrying: the store already holds different bytes at the
    // address, the capture contradicts the authoritative root, or an operation id names another payload. A stale or
    // uncertain fence blocks the whole activation through its publication queue instead.
    private static bool IsPermanentRefusal(WorldAuthorityStoreOutcomeKind kind) => kind is
        WorldAuthorityStoreOutcomeKind.AlreadyExists or
        WorldAuthorityStoreOutcomeKind.PreconditionFailed or
        WorldAuthorityStoreOutcomeKind.OperationConflict;

    // Runs on the tick thread at a master boundary (the activation mailbox or the master step), where no row's tick is
    // in flight. Only the cut holds the row's authority gate (TryCaptureRow); the image is encoded on the thread pool
    // and the upload joins the publication queue after the gate is released. A journal batch or crossing record queued
    // between the cut and the upload lands first and stays in the tail the checkpoint does not cover: the cut's
    // coverage read was queued inside the gate, and the store keeps every entry past it.
    // With reuseUnchanged, a row that has neither stepped nor journaled since its last queued capture is quiescent: its
    // capture's bytes are uploaded again, and nothing is captured, encoded or held under the gate.
    private bool TryQueueCheckpoint(WorldInstance row, WorldAuthorityIdentity identity, CancellationToken cancellationToken,
        out Task<WorldAuthorityStoreOutcome>? upload, out string outcome, bool reuseUnchanged = false) {
        var bookkeeping = m_rows[row.Name];
        RowCapture capture;

        if (
            reuseUnchanged &&
            (bookkeeping.QueuedCapture is { } queued) &&
            queued.Coverage.IsCompletedSuccessfully &&
            !queued.Encoded.IsFaulted &&
            !queued.Encoded.IsCanceled &&
            (queued.Tick == row.CompletedTicks) &&
            (queued.Admitted == Volatile.Read(location: ref bookkeeping.JournalAdmitted))
        ) {
            capture = queued;
        } else if (TryCaptureRow(
            image: out var image,
            outcome: out outcome,
            row: row
        )) {
            var checkpoint = image!.Checkpoint;

            capture = new RowCapture(
                Admitted: image.Admitted,
                AdmittedBytes: image.AdmittedBytes,
                Coverage: image.Coverage,
                // The encode is one background unit on the silo's pool, off the step and beneath the frame's class.
                Encoded: (m_jobs ?? Puck.Hosting.Jobs.JobPool.Offline).Run(jobClass: Puck.Abstractions.Jobs.JobClass.Bake, work: _ => WorldAuthorityCheckpointCodec.Encode(checkpoint: checkpoint)).Outcome,
                Tick: image.Tick
            );
        } else {
            upload = null;
            return false;
        }
        outcome = "ok";
        upload = QueueCheckpoint(
            bookkeeping: bookkeeping,
            cancellationToken: cancellationToken,
            capture: capture,
            identity: identity,
            worldId: row.Name
        );
        return true;
    }
    // The cut: the row's image, its host slice, and its journal boundary, taken in one hold of the row's authority
    // gate. The gate is what keeps the cut consistent against the threads that still reach the authority outside the
    // row's own step and its mailbox: a federated intent stream publishes its batches on its socket worker, and an
    // extension runtime admits and contributes on its own thread, each inside ExecuteAuthorityOperation; and the
    // journal's batch and admission counts are written under it. The batch flushes and the coverage read joins the
    // row's publication queue inside the hold, so the checkpoint covers exactly the publications its image reflects.
    // The caller stands at a master boundary, so the row's own tick never contends for the gate, and the hold ends
    // before the image is encoded. Fixture captures take the same cut and encode it themselves.
    private bool TryCaptureRow(WorldInstance row, out RowImage? image, out string outcome) {
        lock (row.Server.AuthorityGate) {
            if (!row.Server.TryCaptureCheckpoint(
                checkpoint: out var checkpoint,
                hostRow: Instances.CaptureRow(row: row),
                reason: out var reason
            )) {
                image = null;
                outcome = reason;
                return false;
            }
            var bookkeeping = m_rows[row.Name];

            FlushJournal(bookkeeping);
            image = new(
                Admitted: Volatile.Read(location: ref bookkeeping.JournalAdmitted),
                AdmittedBytes: Volatile.Read(location: ref bookkeeping.JournalAdmittedBytes),
                Checkpoint: checkpoint!,
                Coverage: bookkeeping.Publications.After(operation: static published => Task.FromResult(result: published.JournalSequence)),
                Tick: row.CompletedTicks
            );
        }
        outcome = "ok";
        return true;
    }
    // Runs on the tick thread: the upload joins the row's publication queue, and the row's bookkeeping names it.
    private Task<WorldAuthorityStoreOutcome> QueueCheckpoint(RowCapture capture, WorldAuthorityIdentity identity, string worldId,
        RowBookkeeping bookkeeping, CancellationToken cancellationToken) {
        var queued = UploadCheckpointAsync(
            bookkeeping: bookkeeping,
            cancellationToken: cancellationToken,
            capture: capture,
            identity: identity,
            worldId: worldId
        );

        bookkeeping.CheckpointUpload = queued;
        bookkeeping.QueuedCapture = capture;
        if (bookkeeping.CadenceRequested) {
            bookkeeping.CadenceUpload = queued;
        }
        return queued;
    }
    private async Task<WorldAuthorityStoreOutcome> UploadCheckpointAsync(RowCapture capture, WorldAuthorityIdentity identity, string worldId,
        RowBookkeeping bookkeeping, CancellationToken cancellationToken) {
        WorldAuthorityStoreOutcome outcome;

        try {
            // An image the codec refuses fails this write by name, as any other write that throws does.
            outcome = await bookkeeping.Publications.Enqueue(cancellationToken: cancellationToken, write: async fence => await m_store.WriteCheckpointAsync(
                cancellationToken: cancellationToken,
                encoded: await capture.Encoded.ConfigureAwait(continueOnCapturedContext: false),
                identity: identity,
                tick: capture.Tick,
                fence: fence,
                capturedJournalSequence: await capture.Coverage.ConfigureAwait(continueOnCapturedContext: false)
            ).ConfigureAwait(continueOnCapturedContext: false)).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException error) {
            Record(landed: WorldAuthorityStoreOutcome.Failed(detail: error.Message));
            throw;
        }
        Record(landed: outcome);
        return outcome;

        void Record(WorldAuthorityStoreOutcome landed) => Post(action: () => {
            if (!m_rows.TryGetValue(key: worldId, value: out var current) || !ReferenceEquals(objA: current, objB: bookkeeping)) { return; }
            bookkeeping.LastCheckpointOutcome = (landed.Ok
                ? "ok"
                : $"failed ({landed.Detail})"
            );
            if (landed.PublishedRoot is not { } published) { return; }
            bookkeeping.RetiredObjects += landed.RetiredObjects;
            if (landed.RetentionFailure is { } failure) {
                bookkeeping.LastCheckpointOutcome = $"ok (retention will retry: {failure})";
                bookkeeping.RetentionFailure = failure;
                bookkeeping.RetentionFailures++;
                // Once per failing streak, at the limit private health judges: the operator's signal for leaked storage.
                if (bookkeeping.RetentionFailures == RetentionFailureLimit) {
                    Console.Error.WriteLine(value: $"[silo.retention: '{worldId}' cannot delete superseded checkpoints ({failure}); storage leaks until it can]");
                }
            } else {
                bookkeeping.RetentionFailure = null;
                bookkeeping.RetentionFailures = 0;
            }
            bookkeeping.CheckpointTimestamp = m_clock.GetTimestamp();
            bookkeeping.LastCheckpointOrdinal = published.Root.CheckpointOrdinal;
            bookkeeping.LastCheckpointTick = published.Root.CheckpointTick;
            if (published.Root.CheckpointTick == capture.Tick) {
                bookkeeping.CheckpointAdmitted = capture.Admitted;
                bookkeeping.CheckpointAdmittedBytes = capture.AdmittedBytes;
            }
            bookkeeping.UncoveredTimestamp = null;
            bookkeeping.CadenceRefusal = null;
            if (ReferenceEquals(objA: bookkeeping.QueuedCapture, objB: capture)) {
                bookkeeping.QueuedCapture = null;
            }
        });
    }
}
