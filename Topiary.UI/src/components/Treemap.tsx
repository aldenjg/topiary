import { useEffect, useMemo, useRef, useState } from 'react';
import type { MouseEvent, RefObject } from 'react';
import { X } from 'lucide-react';
import { useStore } from '../store';
import { buildMap, layoutMap, tileAt } from '../treemap';
import type { Tile } from '../treemap';
import { CATEGORIES, folderAbove, formatBytes, formatCount, formatShare, pathKey, sizeOf } from '../utils';

const FONT = '11px "Segoe UI Variable Text", "Segoe UI", sans-serif';

/**
 * The scan drawn to scale: every area is as large as what it stands for. It shows
 * nothing the tree above does not list, so it is a picture to screen readers.
 */
export function Treemap({
  onSelect,
  onOpen,
  onMenu,
}: {
  onSelect: (path: string) => void;
  onOpen: (path: string, kind: 'folder' | 'file') => void;
  onMenu: (path: string, kind: 'folder' | 'file', at: { x: number; y: number }) => void;
}) {
  const items = useStore((s) => s.treemap);
  const rootPath = useStore((s) => s.currentPath);
  const sizeBasis = useStore((s) => s.sizeBasis);
  const recycled = useStore((s) => s.recycled);
  const isScanning = useStore((s) => s.isScanning);
  const selected = useStore((s) => s.selection.folders);
  const showTreemap = useStore((s) => s.showTreemap);

  const area = useRef<HTMLDivElement>(null);
  const base = useRef<HTMLCanvasElement>(null);
  const overlay = useRef<HTMLCanvasElement>(null);
  const { width, height } = useSize(area);
  const [hover, setHover] = useState<{ tile: Tile; x: number; y: number } | null>(null);

  const root = useMemo(() => (items ? buildMap(items, rootPath) : null), [items, rootPath]);
  const tiles = useMemo(
    () => (root ? layoutMap(root, width, height, sizeBasis, recycled) : []),
    [root, width, height, sizeBasis, recycled],
  );
  const byPath = useMemo(() => {
    const map = new Map<string, Tile>();
    for (const tile of tiles) if (tile.kind !== 'gone') for (const path of tile.paths) map.set(pathKey(path), tile);
    return map;
  }, [tiles]);

  useEffect(() => {
    const context = prepare(base.current, width, height);
    if (context) drawTiles(context, tiles);
  }, [tiles, width, height]);

  const hovered = hover && tiles.includes(hover.tile) ? hover : null;
  const hoveredTile = hovered?.tile;
  useEffect(() => {
    const context = prepare(overlay.current, width, height);
    if (!context) return;
    if (hoveredTile) outline(context, hoveredTile, 'rgba(255,255,255,0.75)', 1);
    const tile = selected ? byPath.get(pathKey(selected)) : undefined;
    // Outlining the whole map would say nothing.
    if (tile && tile.node !== root) outline(context, tile, '#fff', 2);
  }, [hoveredTile, selected, byPath, root, width, height]);

  const tileFor = (event: MouseEvent) => {
    const box = area.current!.getBoundingClientRect();
    const tile = tileAt(tiles, event.clientX - box.left, event.clientY - box.top);
    return tile?.kind === 'gone' ? null : tile;
  };
  const kindOf = (tile: Tile) => (tile.kind === 'file' ? 'file' : 'folder');

  return (
    <div className="flex h-full flex-col">
      <div className="flex h-[26px] shrink-0 items-center gap-x-4 overflow-hidden bg-surface pl-3 text-xs text-ink-secondary">
        {CATEGORIES.map((category) => (
          <span key={category.id} className="flex shrink-0 items-center gap-1.5">
            <span className="h-2.5 w-2.5" style={{ backgroundColor: category.color }} />
            {category.label}
          </span>
        ))}
        <span className="flex shrink-0 items-center gap-1.5" title="Too small to draw one by one">
          <span className="h-2.5 w-2.5 bg-tile-rest" />
          Smaller items
        </span>
        <button
          onClick={() => showTreemap(false)}
          aria-label="Hide the treemap"
          title="Hide the treemap"
          className="ml-auto flex h-full w-8 shrink-0 items-center justify-center text-ink-muted hover:bg-raised hover:text-ink"
        >
          <X className="h-3.5 w-3.5" />
        </button>
      </div>

      <div
        ref={area}
        role="img"
        aria-label={`Treemap of ${rootPath}. The folder tree above lists the same contents.`}
        className="relative min-h-0 flex-1 overflow-hidden bg-field"
        onMouseMove={(event) => {
          const tile = tileFor(event);
          setHover(tile && { tile, x: event.clientX, y: event.clientY });
        }}
        onMouseLeave={() => setHover(null)}
        onMouseDown={(event) => {
          event.preventDefault(); // the tree keeps the keyboard focus
          const tile = tileFor(event);
          if (tile) onSelect(tile.node.path);
        }}
        onDoubleClick={(event) => {
          const tile = tileFor(event);
          if (tile) onOpen(tile.node.path, kindOf(tile));
        }}
        onContextMenu={(event) => {
          event.preventDefault();
          const tile = tileFor(event);
          setHover(null);
          if (tile) onMenu(tile.node.path, kindOf(tile), { x: event.clientX, y: event.clientY });
        }}
      >
        <canvas ref={base} className="absolute inset-0 h-full w-full" />
        <canvas ref={overlay} className="absolute inset-0 h-full w-full" />
        {tiles.length === 0 && (
          <p className="absolute inset-0 flex items-center justify-center text-ink-muted">
            {isScanning
              ? 'The treemap is drawn when the scan finishes.'
              : items === null
                ? 'Drawing the treemap…'
                : 'There is nothing to draw for this scan.'}
          </p>
        )}
      </div>
      {hovered && root && <Tooltip {...hovered} total={sizeOf(root, sizeBasis)} />}
    </div>
  );
}

function Tooltip({ tile, x, y, total }: { tile: Tile; x: number; y: number; total: number }) {
  const { node, kind } = tile;
  const count = node.fileCount.toLocaleString();
  const title =
    kind === 'rest'
      ? 'Smaller items'
      : kind === 'group'
        ? node.name
          ? `${count} smaller ${node.name} files`
          : `${count} smaller files without an extension`
        : tile.label;
  const where = kind === 'rest' || kind === 'group' ? node.path : folderAbove(node.path);
  const left = x > window.innerWidth - 380;
  const above = y > window.innerHeight - 90;

  return (
    <div
      className="pointer-events-none fixed z-30 max-w-[360px] border border-baseline bg-surface px-2.5 py-1.5 text-xs shadow-lg shadow-black/50"
      style={{
        ...(left ? { right: window.innerWidth - x + 12 } : { left: x + 14 }),
        ...(above ? { bottom: window.innerHeight - y + 10 } : { top: y + 18 }),
      }}
    >
      <div className="break-words text-ink">{title}</div>
      <div className="tabular-nums text-ink-secondary">
        {formatBytes(tile.size)}, {formatShare(total > 0 ? tile.size / total : 0)} of this scan
        {kind === 'folder' && `, ${formatCount(node.fileCount, 'file')}`}
      </div>
      <div className="break-all text-ink-muted">{where}</div>
    </div>
  );
}

// ---------------------------------------------------------------------------
// Drawing
// ---------------------------------------------------------------------------

/** Sizes a canvas to real pixels and clears it, ready to draw in CSS pixels. */
function prepare(canvas: HTMLCanvasElement | null, width: number, height: number) {
  const context = canvas?.getContext('2d');
  if (!canvas || !context || width === 0 || height === 0) return null;
  const ratio = window.devicePixelRatio || 1;
  canvas.width = Math.round(width * ratio);
  canvas.height = Math.round(height * ratio);
  context.setTransform(ratio, 0, 0, ratio, 0, 0);
  return context;
}

/** Edges on whole pixels, so the gaps between tiles are even and sharp. */
function snap(tile: Tile) {
  const x = Math.round(tile.x);
  const y = Math.round(tile.y);
  return { x, y, w: Math.round(tile.x + tile.w) - x, h: Math.round(tile.y + tile.h) - y };
}

function drawTiles(context: CanvasRenderingContext2D, tiles: Tile[]) {
  const style = getComputedStyle(document.documentElement);
  const color = (name: string) => style.getPropertyValue(`--color-${name}`).trim();
  const fills = new Map(CATEGORIES.map((c) => [c.id, color(`cat-${c.id}`)]));
  const frames = [color('tile-folder'), color('tile-folder-in')];
  const [rest, plane] = [color('tile-rest'), color('field')];

  context.font = FONT;
  context.textBaseline = 'middle';

  for (const tile of tiles) {
    const { x, y, w, h } = snap(tile);
    if (w < 1 || h < 1) continue;
    // The gap to the next tile, unless that is all there would be.
    const iw = w > 2 ? w - 1 : w;
    const ih = h > 2 ? h - 1 : h;

    if (tile.kind === 'gone') {
      context.fillStyle = plane;
      context.fillRect(x, y, iw, ih);
    } else if (tile.kind === 'rest') {
      context.fillStyle = rest;
      context.fillRect(x, y, iw, ih);
    } else if (tile.category) {
      const fill = fills.get(tile.category)!;
      context.fillStyle = fill;
      context.fillRect(x, y, iw, ih);
      if (iw * ih > 30) shade(context, x, y, iw, ih);
      if (w >= 48 && h >= 18) label(context, tile, x, y, w, h, isLight(fill) ? '#111' : '#fff');
    } else if (tile.header > 0) {
      context.fillStyle = frames[tile.depth % 2];
      context.fillRect(x, y, iw, ih);
      context.fillStyle = color('ink-secondary');
      const size = formatBytes(tile.size);
      const room = w - 12;
      const sizeWidth = context.measureText(size).width;
      const showSize = room > sizeWidth + 60;
      write(context, tile.label, x + 5, y + tile.header / 2, showSize ? room - sizeWidth - 8 : room);
      if (showSize) {
        context.fillStyle = color('ink-muted');
        context.fillText(size, x + w - 6 - sizeWidth, y + tile.header / 2);
      }
    }
  }
}

/** Light from the top left, which makes neighbours of one colour read as separate things. */
function shade(context: CanvasRenderingContext2D, x: number, y: number, w: number, h: number) {
  const light = context.createLinearGradient(x, y, x + w, y + h);
  light.addColorStop(0, 'rgba(255,255,255,0.14)');
  light.addColorStop(0.45, 'rgba(0,0,0,0.04)');
  light.addColorStop(1, 'rgba(0,0,0,0.34)');
  context.fillStyle = light;
  context.fillRect(x, y, w, h);
}

function label(context: CanvasRenderingContext2D, tile: Tile, x: number, y: number, w: number, h: number, ink: string) {
  context.fillStyle = ink;
  const { node, kind } = tile;
  const name = kind === 'group' ? (node.name ? `*${node.name}` : 'no extension') : node.name;
  write(context, name, x + 5, y + 10, w - 10);
  if (h >= 34 && w >= 56) {
    context.globalAlpha = 0.8;
    write(context, formatBytes(tile.size), x + 5, y + 24, w - 10);
    context.globalAlpha = 1;
  }
}

/** Text cut to fit, or nothing when hardly any of it would. */
function write(context: CanvasRenderingContext2D, text: string, x: number, y: number, room: number) {
  if (context.measureText(text).width > room) {
    let low = 0;
    let high = text.length;
    while (low < high) {
      const middle = Math.ceil((low + high) / 2);
      if (context.measureText(text.slice(0, middle) + '…').width <= room) low = middle;
      else high = middle - 1;
    }
    if (low < 3) return;
    text = text.slice(0, low) + '…';
  }
  context.fillText(text, x, y);
}

function outline(context: CanvasRenderingContext2D, tile: Tile, color: string, width: number) {
  const { x, y, w, h } = snap(tile);
  const line = (inset: number, stroke: string, thickness: number) => {
    context.strokeStyle = stroke;
    context.lineWidth = thickness;
    context.strokeRect(x + inset, y + inset, Math.max(1, w - 1 - inset * 2), Math.max(1, h - 1 - inset * 2));
  };
  line(width / 2, color, width);
  // A dark line inside keeps it visible on light tiles.
  if (w > 8 && h > 8) line(width + 0.5, 'rgba(0,0,0,0.6)', 1);
}

function isLight(hex: string): boolean {
  const [r, g, b] = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
  return r * 0.299 + g * 0.587 + b * 0.114 > 150;
}

function useSize(element: RefObject<HTMLElement | null>) {
  const [size, setSize] = useState({ width: 0, height: 0 });
  useEffect(() => {
    const observer = new ResizeObserver(([entry]) => {
      const { width, height } = entry.contentRect;
      setSize({ width, height });
    });
    observer.observe(element.current!);
    return () => observer.disconnect();
  }, [element]);
  return size;
}
