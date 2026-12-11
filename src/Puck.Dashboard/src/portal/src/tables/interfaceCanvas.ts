// Draws a laid-out interface frame (Puck.World.Interface's InterfaceFrame) on a Canvas 2D context: boxes, glyph runs
// each glyph at the position the engine's text layout gave it, and images. Nothing here lays anything out or decides
// what a node is; the engine's frame says where everything goes and the page only paints it, at the device's pixel
// ratio so it stays crisp on a phone.
import type { InterfaceFrame, InterfacePaint } from "../native/engineTypes";

/** Where a frame's images come from: a decoded bitmap for a creation's name, or `null` while none is ready, which
 * draws the image's stand-in. */
export type InterfaceImages = (name: string) => CanvasImageSource | null;

// A creation's name read as a card (`card-<suit>-<rank>`), for an image's stand-in while no bitmap is ready.
const SUITS: Readonly<Record<string, { glyph: string; red: boolean }>> = {
  c: { glyph: "♣", red: false },
  d: { glyph: "♦", red: true },
  h: { glyph: "♥", red: true },
  s: { glyph: "♠", red: false },
};

function roundedRect(context: CanvasRenderingContext2D, x: number, y: number, width: number, height: number, radius: number): void {
  const r = Math.max(0, Math.min(radius, width / 2, height / 2));

  context.beginPath();
  context.roundRect(x, y, width, height, r);
}

function drawStandIn(context: CanvasRenderingContext2D, name: string, x: number, y: number, width: number, height: number, fontFamily: string): void {
  const card = /^card-([cdhs])-(\w+)$/.exec(name);
  const radius = Math.min(width, height) * 0.08;

  roundedRect(context, x, y, width, height, radius);

  if (name === "card-back") {
    context.fillStyle = "#1E5961";
    context.fill();
    context.strokeStyle = "#E0A13A";
    context.lineWidth = Math.max(1, width * 0.04);
    context.stroke();

    return;
  }

  context.fillStyle = "#EFE3C8";
  context.fill();
  context.strokeStyle = "#20160A";
  context.lineWidth = 1;
  context.stroke();

  if (card) {
    const suit = SUITS[card[1]];

    context.fillStyle = suit.red ? "#C0392B" : "#20160A";
    context.font = `${Math.round(width * 0.32)}px ${fontFamily}`;
    context.textBaseline = "top";
    context.fillText(card[2].toUpperCase(), x + width * 0.1, y + height * 0.06);
    context.font = `${Math.round(width * 0.5)}px ${fontFamily}`;
    context.textBaseline = "middle";
    context.textAlign = "center";
    context.fillText(suit.glyph, x + width / 2, y + height * 0.6);
    context.textAlign = "start";
  }
}

function drawPaint(context: CanvasRenderingContext2D, paint: InterfacePaint, x: number, y: number, width: number, height: number, fontFamily: string, images: InterfaceImages): void {
  switch (paint.kind) {
    case "Box":
      roundedRect(context, x, y, width, height, paint.radius);
      if (paint.fill) {
        context.fillStyle = paint.fill;
        context.fill();
      }
      if (paint.stroke && paint.strokeWidth > 0) {
        context.strokeStyle = paint.stroke;
        context.lineWidth = paint.strokeWidth;
        context.stroke();
      }

      break;
    case "Text":
      context.fillStyle = paint.ink ?? "#000000";
      context.font = `${paint.em}px ${fontFamily}`;
      context.textBaseline = "alphabetic";
      for (const glyph of paint.glyphs ?? []) {
        context.fillText(glyph.text, x + glyph.x, y + paint.baseline);
      }

      break;
    case "Image": {
      const bitmap = paint.image ? images(paint.image) : null;

      if (bitmap) {
        context.drawImage(bitmap, x, y, width, height);
      } else if (paint.image) {
        drawStandIn(context, paint.image, x, y, width, height, fontFamily);
      }

      break;
    }
  }
}

/** Draws `frame` on `canvas`, sizing the canvas's backing store to the frame at `pixelRatio`. */
export function drawInterfaceFrame(canvas: HTMLCanvasElement, frame: InterfaceFrame, pixelRatio: number, fontFamily: string, images: InterfaceImages): void {
  const width = Math.round(frame.width * pixelRatio);
  const height = Math.round(frame.height * pixelRatio);

  if (canvas.width !== width) canvas.width = width;
  if (canvas.height !== height) canvas.height = height;

  const context = canvas.getContext("2d");

  if (!context) return;

  context.setTransform(pixelRatio, 0, 0, pixelRatio, 0, 0);
  context.clearRect(0, 0, frame.width, frame.height);

  for (const node of frame.nodes) {
    for (const paint of node.paint) {
      drawPaint(context, paint, node.x, node.y, node.width, node.height, fontFamily, images);
    }
  }
}
