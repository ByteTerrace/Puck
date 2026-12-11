import { Center, Loader, Stack, Text } from "@mantine/core";
import { useCallback, useEffect, useRef, useState } from "react";
import { bootEngineFromOfficial } from "../../native/engineBoot";
import type { InterfaceFrame, WorldEngine } from "../../native/engineTypes";
import type { ResolvedOfficial } from "../../official/officialBase";
import { loadOfficial } from "../../official/officialClient";
import { drawInterfaceFrame } from "../../tables/interfaceCanvas";
import { loadTableDocument, loadTableFont, openTable, runTable, type TableSession } from "../../tables/tableSession";
import classes from "./TablePlay.module.css";

/** The surface a table's phone presentation authors, and the seat a solo player plays. */
const SURFACE = "phone";
const SEAT = "seat1";
/** The widest the phone surface is laid out, in CSS pixels: a wider window centres a phone-wide table rather than
 * stretching it. */
const MAXIMUM_WIDTH = 480;
/** The family the page draws the table's own font under, once it has loaded the font's verified bytes. */
const TABLE_FONT = "PuckTableFont";

type Phase =
  | { kind: "loading"; step: string }
  | { kind: "playing" }
  | { kind: "refused"; reason: string };

function base64(bytes: Uint8Array): string {
  let text = "";

  for (let index = 0; index < bytes.length; index += 0x8000) {
    text += String.fromCharCode(...bytes.subarray(index, index + 0x8000));
  }

  return btoa(text);
}

function viewport(): { width: number; height: number } {
  return { width: Math.min(window.innerWidth, MAXIMUM_WIDTH), height: window.innerHeight };
}

/**
 * A table world played in the page: the engine runs the table's authority in a worker, the page steps it at the
 * document's rate, lays the table's phone surface out for the window, draws the frame on a canvas, and projects every
 * button of the frame into a native HTML button at its rectangle. A tap, a key and a screen reader all press those
 * buttons, and each press activates the engine's node through the one activation path, so the authority judges it as
 * the seat's move.
 */
export function TablePlay({ official, table }: { official: ResolvedOfficial; table: string }) {
  const canvas = useRef<HTMLCanvasElement>(null);
  const session = useRef<TableSession | null>(null);
  const [phase, setPhase] = useState<Phase>({ kind: "loading", step: "Loading the table" });
  const [frame, setFrame] = useState<InterfaceFrame | null>(null);
  const [fontFamily, setFontFamily] = useState("system-ui, sans-serif");

  const relayout = useCallback(async () => {
    const current = session.current;

    if (!current) return;

    const { width, height } = viewport();

    setFrame(await current.frame(SURFACE, width, height));
  }, []);

  useEffect(() => {
    const abort = new AbortController();
    let engine: WorldEngine | null = null;

    void (async () => {
      try {
        const load = await loadOfficial(official);

        setPhase({ kind: "loading", step: "Starting the engine" });
        engine = await bootEngineFromOfficial(load, { mode: "worker", signal: abort.signal });

        const documentText = await loadTableDocument(load, `official/tables/${table}`);
        const font = await loadTableFont(load, documentText);

        if (font) {
          await engine.interfaceFont(base64(font.bytes));

          const face = new FontFace(TABLE_FONT, new Uint8Array(font.bytes));

          document.fonts.add(await face.load());
          setFontFamily(`${TABLE_FONT}, system-ui, sans-serif`);
        }

        setPhase({ kind: "loading", step: "Dealing" });
        session.current = await openTable(engine, documentText, SEAT);

        if (abort.signal.aborted) return;

        setPhase({ kind: "playing" });
        await relayout();
        runTable(
          session.current,
          { now: () => performance.now(), nextFrame: (callback) => { const id = requestAnimationFrame(callback); return () => cancelAnimationFrame(id); } },
          () => void relayout(),
          (error) => setPhase({ kind: "refused", reason: String(error) }),
          abort.signal,
        );
      } catch (error) {
        if (!abort.signal.aborted) setPhase({ kind: "refused", reason: error instanceof Error ? error.message : String(error) });
      }
    })();

    const resized = () => void relayout();

    window.addEventListener("resize", resized);

    return () => {
      abort.abort();
      window.removeEventListener("resize", resized);
      void session.current?.close();
      session.current = null;
      void engine?.dispose();
    };
  }, [official, table, relayout]);

  useEffect(() => {
    if (frame && canvas.current) {
      drawInterfaceFrame(canvas.current, frame, window.devicePixelRatio || 1, fontFamily, () => null);
    }
  }, [frame, fontFamily]);

  const activate = (node: string) => {
    void session.current?.activate(SURFACE, node);
  };

  if (phase.kind !== "playing" || !frame) {
    return (
      <Center className={classes.page}>
        <Stack align="center" gap="sm">
          {phase.kind === "refused" ? <Text c="red">{phase.reason}</Text> : <Loader />}
          <Text c="dimmed">{phase.kind === "loading" ? phase.step : "The table could not open."}</Text>
        </Stack>
      </Center>
    );
  }

  const buttons = frame.nodes.filter((node) => node.role === "button").sort((a, b) => a.focusOrder - b.focusOrder);

  return (
    <main className={classes.page}>
      <div className={classes.table} style={{ width: frame.width, height: frame.height }}>
        <canvas aria-hidden className={classes.canvas} ref={canvas} style={{ width: frame.width, height: frame.height }} />
        <div className={classes.readout}>
          {frame.nodes.filter((node) => node.role !== "button" && node.label).map((node) => <p key={node.id}>{node.label}</p>)}
        </div>
        {buttons.map((node) => (
          <button
            aria-label={node.label ?? undefined}
            className={classes.control}
            disabled={!node.enabled}
            key={node.id}
            onClick={() => activate(node.id)}
            style={{ left: node.x, top: node.y, width: node.width, height: node.height }}
            type="button"
          />
        ))}
      </div>
    </main>
  );
}

export default TablePlay;
