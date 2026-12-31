import { describe, expect, it } from 'vitest';
import { demoTreemap } from './demo';
import { buildMap, layoutMap, squarify, tileAt } from './treemap';
import type { Tile } from './treemap';
import type { TreemapItem } from './types';

const item = (parent: number, kind: TreemapItem['kind'], name: string, size: number, allocated = size): TreemapItem => ({
  parent,
  kind,
  name,
  bytes: size,
  allocatedBytes: allocated,
  fileCount: 1,
});

/** C:\ with a 600 folder holding a 400 video and 200 of small files, and a 400 file. */
const sample = [
  item(-1, 'folder', 'C:\\', 1000),
  item(0, 'folder', 'Media', 600),
  item(1, 'file', 'film.mp4', 400),
  item(1, 'group', '.jpg', 150),
  item(0, 'file', 'pagefile.sys', 400),
];
const layout = (items: TreemapItem[], recycled: string[] = [], basis: 'logical' | 'allocated' = 'allocated') =>
  layoutMap(buildMap(items, 'C:\\')!, 1000, 500, basis, recycled);
const named = (tiles: Tile[], label: string) => tiles.find((t) => t.label === label)!;
const areaOf = (tile: Tile) => tile.w * tile.h;

describe('squarify', () => {
  it('fills the box, with areas in proportion and tiles close to square', () => {
    const sizes = [6, 6, 4, 3, 2, 2, 1];
    const boxes: { x: number; y: number; w: number; h: number }[] = [];
    squarify(sizes, { x: 10, y: 20, w: 600, h: 400 }, (i, box) => (boxes[i] = box));

    sizes.forEach((size, i) => expect(boxes[i].w * boxes[i].h).toBeCloseTo((size / 24) * 240_000, 3));
    for (const b of boxes) {
      expect(b.x).toBeGreaterThanOrEqual(10);
      expect(b.y).toBeGreaterThanOrEqual(20);
      expect(b.x + b.w).toBeLessThanOrEqual(610.001);
      expect(b.y + b.h).toBeLessThanOrEqual(420.001);
      expect(Math.max(b.w / b.h, b.h / b.w)).toBeLessThan(4);
    }
  });
});

describe('the treemap', () => {
  it('works out paths from names, with a group belonging to its folder', () => {
    const root = buildMap(sample, 'C:\\')!;

    expect(root.children[0].path).toBe('C:\\Media');
    expect(root.children[0].children.map((c) => c.path)).toEqual(['C:\\Media\\film.mp4', 'C:\\Media']);
    expect(buildMap([], 'C:\\')).toBeNull();
  });

  it('gives areas in proportion to size', () => {
    const tiles = layout(sample);

    expect(areaOf(named(tiles, 'Media'))).toBeCloseTo(300_000, 3);
    expect(areaOf(named(tiles, 'pagefile.sys'))).toBeCloseTo(200_000, 3);
  });

  it('shows what a folder holds beyond the listed entries, at its size', () => {
    const rest = layout(sample).filter((t) => t.kind === 'rest');

    expect(rest).toHaveLength(1);
    expect(rest[0]).toMatchObject({ size: 50, node: { path: 'C:\\Media' } });
  });

  it('keeps a folder at its measured size when its hard links list more than that', () => {
    const tiles = layout([
      item(-1, 'folder', 'C:\\', 1000),
      item(0, 'folder', 'WinSxS', 500),
      item(1, 'file', 'a.dll', 900),
      item(1, 'file', 'b.dll', 900),
      item(0, 'folder', 'Users', 500),
    ]);
    const folder = named(tiles, 'WinSxS');

    expect(areaOf(folder)).toBeCloseTo(250_000, 3);
    expect(areaOf(named(tiles, 'a.dll')) + areaOf(named(tiles, 'b.dll'))).toBeLessThanOrEqual(areaOf(folder));
    expect(named(tiles, 'a.dll').size).toBe(900);
  });

  it('merges folders that hold nothing but one other folder', () => {
    const tiles = layout([
      item(-1, 'folder', 'C:\\', 1000),
      item(0, 'folder', 'Docker', 1000),
      item(1, 'folder', 'wsl', 1000),
      item(2, 'file', 'ext4.vhdx', 1000),
    ]);

    expect(tiles.map((t) => t.label)).toEqual(['C:\\', 'Docker\\wsl', 'ext4.vhdx']);
    expect(tiles[1].paths).toEqual(['C:\\Docker', 'C:\\Docker\\wsl']);
  });

  it('follows the size the table is sorted by', () => {
    const sparse = [
      item(-1, 'folder', 'C:\\', 1000, 100),
      item(0, 'file', 'sparse.vhdx', 900, 0),
      item(0, 'file', 'real.iso', 100, 100),
    ];

    expect(named(layout(sparse, [], 'logical'), 'sparse.vhdx')).toBeDefined();
    expect(named(layout(sparse), 'sparse.vhdx')).toBeUndefined();
  });

  it('blanks what was recycled without moving anything else', () => {
    const before = layout(sample);
    const after = layout(sample, ['c:\\media']);

    expect(named(after, 'Media').kind).toBe('gone');
    expect(named(after, 'film.mp4')).toBeUndefined();
    expect(named(after, 'pagefile.sys')).toEqual(named(before, 'pagefile.sys'));
  });

  it('finds the innermost thing at a point', () => {
    const tiles = layout(sample);
    const film = named(tiles, 'film.mp4');

    expect(tileAt(tiles, film.x + 5, film.y + 5)).toBe(film);
    expect(tileAt(tiles, named(tiles, 'Media').x + 5, named(tiles, 'Media').y + 5)?.label).toBe('Media');
    expect(tileAt(tiles, -1, 5)).toBeNull();
  });

  it('never lists more in a sample folder than the folder holds', () => {
    const nodes = demoTreemap();
    nodes.forEach((folder, i) => {
      const inside = nodes.filter((n) => n.parent === i).reduce((sum, n) => sum + n.allocatedBytes, 0);
      expect(inside).toBeLessThanOrEqual(folder.allocatedBytes + 1000); // rounding to whole bytes
    });
  });
});
