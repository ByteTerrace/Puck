// A table world played in the page: the engine runs the table's authority in the tab (Puck.World.Browser's table
// host, `TableOpen`), the page steps it at the document's own rate, and one player reads it and acts at it as that
// player's principal, through the same disclosure and submission doors a hosted authority applies. Nothing here knows
// a game: a presentation names the rows it reads and the inbox writes it makes.
import type { OfficialLoad } from "../official/officialClient";
import type { InterfaceFrame, TableRow, TableWriteDecision, WorldEngine } from "../native/engineTypes";

/** A running table one player plays. */
export interface TableSession {
  /** The ticks a second the table's document runs at. */
  readonly rateHz: number;
  /** The principal token the player reads and writes as (`seat1`). */
  readonly principal: string;
  /** Reads rows as the player may read them. */
  view(rows: readonly string[]): Promise<TableRow[]>;
  /** Submits one cell write as the player, as the seat's console would; the next step decides it. */
  write(row: string, key: string, value: string): Promise<void>;
  /** Lays one of the table's interface surfaces out for a viewport, as the player is shown it. */
  frame(surface: string, width: number, height: number): Promise<InterfaceFrame>;
  /** Activates a node of a surface as the player: the one path a tap, a key and a screen reader all take. */
  activate(surface: string, node: string): Promise<boolean>;
  /** Advances the table by whole ticks. */
  step(ticks: number): Promise<{ tick: bigint; lastWrite: TableWriteDecision | null }>;
  /** Stops the table and releases its authority. */
  close(): Promise<void>;
}

/** The refusal of a table document the engine would not open. */
export class TableRefusal extends Error {
  constructor(message: string) {
    super(message);
    this.name = "TableRefusal";
  }
}

/** Reads a table world the official tree publishes (one of its composed worlds, such as
 * `official/tables/crazy-eights`), verified against the manifest. */
export async function loadTableDocument(official: OfficialLoad, name: string): Promise<string> {
  if (!official.manifest.composed.some((world) => world.name === name)) {
    throw new TableRefusal(`the official build publishes no world named '${name}'.`);
  }

  return official.composed.get(name);
}

/** Reads the font a table world letters its text in: its text section's default font, which the official build
 * publishes as a `font` asset verified against the font's pin. `null` when the document declares no font, and the page
 * then draws in its own neutral face. */
export async function loadTableFont(official: OfficialLoad, documentText: string): Promise<{ name: string; bytes: Uint8Array } | null> {
  const document = JSON.parse(documentText) as { text?: { defaultFont?: string } };
  const name = document.text?.defaultFont;

  if (!name || !official.assets.names().includes(`font/${name}`)) return null;

  return { name, bytes: await official.assets.bytes(`font/${name}`) };
}

/** Opens a table world's authority in `engine` over `documentText` for the one seat `principal` plays. */
export async function openTable(engine: WorldEngine, documentText: string, principal: string): Promise<TableSession> {
  const opened = await engine.tableOpen(documentText, principal);

  if (!opened.ok) {
    throw new TableRefusal(opened.error ?? opened.errors.map((error) => (error.path ? `${error.path}: ${error.message}` : error.message)).join("\n"));
  }

  const handle = opened.handle;

  return {
    rateHz: opened.rateHz,
    principal,
    view: (rows) => engine.tableView(handle, rows),
    write: (row, key, value) => engine.tableWrite(handle, row, key, value),
    frame: (surface, width, height) => engine.tableFrame(handle, surface, width, height),
    activate: (surface, node) => engine.tableActivate(handle, surface, node),
    step: (ticks) => engine.tableStep(handle, ticks),
    close: () => engine.tableClose(handle),
  };
}

/** What drives a table's clock: the time now in milliseconds, and a way to be called back on the next frame that
 * answers how to cancel it (`performance.now` and `requestAnimationFrame` in a page). */
export interface TableClockSource {
  now(): number;
  nextFrame(callback: () => void): () => void;
}

/** The most ticks one frame steps: a tab returning from the background resumes the table rather than replaying the
 * time it was away, so a long gap never stalls the page catching up. */
const MAXIMUM_TICKS_PER_FRAME = 8;

/** Steps `session` in real time at its document's rate until `signal` aborts, calling `onAdvance` after each frame that
 * advanced it with the tick it reached and the decision on the latest drained write. Ticks are whole, so the remainder
 * of a frame's time carries to the next. A step the engine refuses stops the clock and reaches `onError`. */
export function runTable(
  session: TableSession,
  clock: TableClockSource,
  onAdvance: (advanced: { tick: bigint; lastWrite: TableWriteDecision | null }) => void,
  onError: (error: unknown) => void,
  signal: AbortSignal,
): void {
  if (session.rateHz <= 0) return;

  const tickMilliseconds = 1000 / session.rateHz;
  let last = clock.now();
  let owed = 0;
  let stepping = false;
  let failed = false;
  let cancel: () => void = () => {};

  const frame = () => {
    if (signal.aborted || failed) return;

    const now = clock.now();

    owed = Math.min(owed + (now - last) / tickMilliseconds, MAXIMUM_TICKS_PER_FRAME);
    last = now;

    const ticks = Math.floor(owed);

    if (ticks >= 1 && !stepping) {
      owed -= ticks;
      stepping = true;
      session.step(ticks).then(
        (advanced) => {
          stepping = false;
          if (!signal.aborted) onAdvance(advanced);
        },
        (error: unknown) => {
          failed = true;
          cancel();
          if (!signal.aborted) onError(error);
        },
      );
    }

    cancel = clock.nextFrame(frame);
  };

  signal.addEventListener("abort", () => cancel(), { once: true });
  cancel = clock.nextFrame(frame);
}
