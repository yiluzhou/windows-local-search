// Justified ("Google Photos style") row layout: fills each row edge to edge, preserving aspect ratios.

export interface Box {
  id: number;
  aspect: number; // width / height
}

export interface LaidOut<T extends Box> {
  item: T;
  x: number;
  width: number;
  height: number;
}

export interface Row<T extends Box> {
  y: number;
  height: number;
  items: LaidOut<T>[];
}

export function justify<T extends Box>(items: T[], containerWidth: number, targetHeight: number, gap: number, maxRows?: number): Row<T>[] {
  const rows: Row<T>[] = [];
  if (containerWidth <= 0) return rows;
  let current: T[] = [];
  let aspectSum = 0;
  let y = 0;

  const flush = (last: boolean) => {
    if (current.length === 0) return;
    const gaps = gap * (current.length - 1);
    let height = (containerWidth - gaps) / aspectSum;
    if (last && height > targetHeight * 1.15) height = targetHeight; // don't blow up a short last row
    height = Math.max(60, Math.min(height, targetHeight * 2.2));
    let x = 0;
    const laid = current.map((item) => {
      const width = item.aspect * height;
      const l = { item, x, width, height };
      x += width + gap;
      return l;
    });
    rows.push({ y, height, items: laid });
    y += height + gap;
    current = [];
    aspectSum = 0;
  };

  for (const item of items) {
    const aspect = clampAspect(item.aspect);
    current.push({ ...item, aspect });
    aspectSum += aspect;
    const width = aspectSum * targetHeight + gap * (current.length - 1);
    if (width >= containerWidth) {
      flush(false);
      if (maxRows && rows.length >= maxRows) return rows;
    }
  }
  flush(true);
  return maxRows ? rows.slice(0, maxRows) : rows;
}

function clampAspect(a: number) {
  if (!Number.isFinite(a) || a <= 0) return 1;
  return Math.min(Math.max(a, 0.4), 3.2);
}
