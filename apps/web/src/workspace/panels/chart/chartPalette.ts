type Rgba = readonly [number, number, number, number];

export interface ChartPalette {
  background: string;
  text: string;
  grid: string;
  border: string;
  crosshair: string;
  crosshairLabel: string;
  rise: string;
  fall: string;
  riseVolume: string;
  fallVolume: string;
  line: string;
  areaTop: string;
  areaBottom: string;
  marker: string;
  fontFamily: string;
}

const VOLUME_ALPHA = 0.34;
const AREA_TOP_ALPHA = 0.2;
const resolved = new Map<string, Rgba>();
let probe: CanvasRenderingContext2D | null = null;

/**
 * The tokens are OKLCH; the chart wants sRGB it can blend. Painting one pixel and reading it back is the one
 * conversion every browser agrees on.
 */
function toRgba(color: string): Rgba {
  const key = color.trim();
  const cached = resolved.get(key);
  if (cached) return cached;
  probe ??= document.createElement('canvas').getContext('2d', { willReadFrequently: true });
  if (!probe) return [128, 128, 128, 1];
  probe.clearRect(0, 0, 1, 1);
  probe.fillStyle = key;
  probe.fillRect(0, 0, 1, 1);
  const [r = 0, g = 0, b = 0, a = 255] = probe.getImageData(0, 0, 1, 1).data;
  const value: Rgba = [r, g, b, a / 255];
  resolved.set(key, value);
  return value;
}

const css = ([r, g, b, a]: Rgba, alpha = a) =>
  `rgba(${String(r)}, ${String(g)}, ${String(b)}, ${alpha.toFixed(3)})`;

export function readPalette(element: HTMLElement): ChartPalette {
  const style = getComputedStyle(element);
  const token = (name: string) => toRgba(style.getPropertyValue(name));
  const rise = token('--color-rise');
  const fall = token('--color-fall');
  const line = token('--color-chart-line');
  return {
    background: css(token('--color-surface-sunken')),
    text: css(token('--color-text-faint')),
    grid: css(token('--color-grid')),
    border: css(token('--color-line')),
    crosshair: css(token('--color-text-faint')),
    crosshairLabel: css(token('--color-line-strong')),
    rise: css(rise),
    fall: css(fall),
    riseVolume: css(rise, VOLUME_ALPHA),
    fallVolume: css(fall, VOLUME_ALPHA),
    line: css(line),
    areaTop: css(line, AREA_TOP_ALPHA),
    areaBottom: css(line, 0),
    marker: css(token('--color-warning')),
    fontFamily: style.getPropertyValue('--font-data').trim(),
  };
}
