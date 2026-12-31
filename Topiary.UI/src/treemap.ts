import type { SizeBasis, TreemapItem } from './types';
import { categorize, pathKey, sizeOf } from './utils';

/** A treemap entry with its place in the tree filled in. */
export interface MapNode extends TreemapItem {
  /** For a group, the folder its files are in. */
  path: string;
  children: MapNode[];
}

export interface Tile {
  /**
   * `rest` is what a folder holds beyond the entries big enough to be sent;
   * `gone` is something moved to the Recycle Bin since the scan.
   */
  kind: 'folder' | 'file' | 'group' | 'rest' | 'gone';
  node: MapNode;
  x: number;
  y: number;
  w: number;
  h: number;
  size: number;
  /** Category that colours it, or null for a folder's own background. */
  category: string | null;
  /** Height of the name strip across the top of a folder, 0 without one. */
  header: number;
  /** How many framed folders it is inside. */
  depth: number;
  /**
   * What to call it. A folder holding nothing but one other folder shares a tile
   * with it, as `Docker\\wsl\\data`; `node` is then the innermost of them.
   */
  label: string;
  /** Every folder or file this tile stands for. */
  paths: string[];
}

/** Links the host's flat list into a tree. Parents always come first in it. */
export function buildMap(items: TreemapItem[], rootPath: string): MapNode | null {
  const nodes: MapNode[] = [];
  for (const item of items) {
    const parent = item.parent >= 0 ? nodes[item.parent] : null;
    const path = !parent
      ? rootPath
      : item.kind === 'group'
        ? parent.path
        : parent.path.replace(/\\+$/, '') + '\\' + item.name;
    const node = { ...item, path, children: [] };
    parent?.children.push(node);
    nodes.push(node);
  }
  return nodes[0] ?? null;
}

const HEADER = 17;
const PADDING = 2;
/** A name strip may take up to about a fifth of a folder's height. */
const MIN_FRAME = { width: 72, height: 80 };
/** Below this many square pixels a folder is one tile: its contents could not be told apart. */
const MIN_FOLDER_AREA = 40;

/** Places everything visible in a `width` x `height` box. A folder comes before its contents. */
export function layoutMap(
  root: MapNode,
  width: number,
  height: number,
  basis: SizeBasis,
  recycled: string[] = [],
): Tile[] {
  const gone = new Set(recycled.map(pathKey));
  const tiles: Tile[] = [];
  if (width > 0 && height > 0 && sizeOf(root, basis) > 0) place(root, 0, 0, width, height, 0, true);
  return tiles;

  function place(outer: MapNode, x: number, y: number, w: number, h: number, depth: number, isRoot = false) {
    if (w < 1 || h < 1) return;
    const chain = isRoot ? [outer] : chainFrom(outer, basis);
    const node = chain[chain.length - 1];
    const size = sizeOf(node, basis);
    const paths = node.kind === 'group' ? [] : chain.map((n) => n.path);
    const label = chain.map((n) => n.name).join('\\');
    const tile = { node, x, y, w, h, size, header: 0, depth, label, paths };

    if (gone.size > 0 && paths.some((path) => gone.has(pathKey(path)))) {
      tiles.push({ ...tile, kind: 'gone', category: null });
      return;
    }
    if (node.kind !== 'folder') {
      tiles.push({ ...tile, kind: node.kind, category: categoryOf(node) });
      return;
    }
    if (w * h < MIN_FOLDER_AREA) {
      tiles.push({ ...tile, kind: 'folder', category: mainCategory(node, basis) });
      return;
    }

    const framed = !isRoot && w >= MIN_FRAME.width && h >= MIN_FRAME.height;
    const header = framed ? HEADER : 0;
    const pad = framed ? PADDING : 0;
    tiles.push({ ...tile, kind: 'folder', category: null, header });

    const children = node.children
      .map((child) => ({ child: child as MapNode | null, size: sizeOf(child, basis) }))
      .filter((entry) => entry.size > 0)
      .sort((a, b) => b.size - a.size);
    // Files are listed live and hard links counted once, so the contents can come
    // to more than the folder. The folder's area is the measured figure either way.
    const listed = children.reduce((sum, entry) => sum + entry.size, 0);
    if (size > listed) children.push({ child: null, size: size - listed });

    squarify(
      children.map((entry) => entry.size),
      { x: x + pad, y: y + header, w: w - pad * 2, h: h - header - pad },
      (i, box) => {
        const { child, size: childSize } = children[i];
        if (child) place(child, box.x, box.y, box.w, box.h, framed ? depth + 1 : depth);
        else if (box.w >= 1 && box.h >= 1)
          tiles.push({ ...tile, ...box, kind: 'rest', size: childSize, category: null, label: '', paths: [] });
      },
    );
  }
}

/** A folder and the ones inside it for as long as each holds only the next. */
function chainFrom(node: MapNode, basis: SizeBasis): MapNode[] {
  const chain = [node];
  for (;;) {
    const [only, ...others] = node.children;
    if (!only || others.length > 0 || only.kind !== 'folder') return chain;
    if (sizeOf(only, basis) < sizeOf(node, basis) * 0.995) return chain;
    chain.push(only);
    node = only;
  }
}

interface Box {
  x: number;
  y: number;
  w: number;
  h: number;
}

/**
 * Squarified treemap (Bruls, Huizing, van Wijk): fills the box row by row along its
 * shorter side, growing a row for as long as that makes its tiles closer to square.
 */
export function squarify(sizes: number[], box: Box, place: (index: number, box: Box) => void) {
  const total = sizes.reduce((sum, size) => sum + size, 0);
  let { x, y, w, h } = box;
  if (total <= 0 || w <= 0 || h <= 0) return;
  const scale = (w * h) / total;

  for (let start = 0; start < sizes.length; ) {
    const side = Math.min(w, h);
    if (side <= 0) return;

    let end = start;
    let area = 0;
    let worst = Infinity;
    let largest = 0;
    let smallest = Infinity;
    while (end < sizes.length) {
      const next = sizes[end] * scale;
      const max = Math.max(largest, next);
      const min = Math.min(smallest, next);
      const sum = area + next;
      const ratio = Math.max((side * side * max) / (sum * sum), (sum * sum) / (side * side * min));
      if (ratio > worst) break;
      worst = ratio;
      largest = max;
      smallest = min;
      area = sum;
      end++;
    }

    const depth = area / side;
    let offset = 0;
    for (let i = start; i < end; i++) {
      const length = (sizes[i] * scale) / depth;
      place(
        i,
        w >= h ? { x, y: y + offset, w: depth, h: length } : { x: x + offset, y, w: length, h: depth },
      );
      offset += length;
    }
    if (w >= h) {
      x += depth;
      w -= depth;
    } else {
      y += depth;
      h -= depth;
    }
    start = end;
  }
}

/** The innermost tile at a point: contents come after their folder, so the last match. */
export function tileAt(tiles: Tile[], x: number, y: number): Tile | null {
  for (let i = tiles.length - 1; i >= 0; i--) {
    const t = tiles[i];
    if (x >= t.x && y >= t.y && x < t.x + t.w && y < t.y + t.h) return t;
  }
  return null;
}

function categoryOf(node: MapNode): string {
  if (node.kind === 'group') return categorize(node.name);
  const dot = node.name.lastIndexOf('.');
  return categorize(dot >= 0 ? node.name.slice(dot) : '');
}

/** What a folder too small to draw inside is mostly made of. */
function mainCategory(node: MapNode, basis: SizeBasis): string {
  let at = node;
  while (at.kind === 'folder' && at.children.length > 0)
    at = at.children.reduce((a, b) => (sizeOf(b, basis) > sizeOf(a, basis) ? b : a));
  return at.kind === 'folder' ? 'other' : categoryOf(at);
}
