import type { Bar } from '../../../live/messages';

/** Bars by chart time, so the crosshair can name the bar under it and the close before it. */
export class BarIndex {
  private times: number[] = [];
  private readonly bars = new Map<number, Bar>();

  reset(entries: readonly (readonly [number, Bar])[]): void {
    this.bars.clear();
    for (const [time, bar] of entries) this.bars.set(time, bar);
    this.times = [...this.bars.keys()].sort((a, b) => a - b);
  }

  put(time: number, bar: Bar): void {
    if (!this.bars.has(time)) {
      const last = this.times.at(-1);
      if (last === undefined || time > last) this.times.push(time);
      else this.times.splice(this.insertionPoint(time), 0, time);
    }
    this.bars.set(time, bar);
  }

  at(time: number | undefined): { bar: Bar; previous: Bar | undefined } | null {
    const key = time ?? this.times.at(-1);
    const bar = key === undefined ? undefined : this.bars.get(key);
    if (key === undefined || !bar) return null;
    const before = this.times[this.insertionPoint(key) - 1];
    return { bar, previous: before === undefined ? undefined : this.bars.get(before) };
  }

  private insertionPoint(time: number): number {
    let low = 0;
    let high = this.times.length;
    while (low < high) {
      const middle = (low + high) >> 1;
      if ((this.times[middle] ?? 0) < time) low = middle + 1;
      else high = middle;
    }
    return low;
  }
}

const FIELDS = [
  ['open', 'A'],
  ['high', 'Y'],
  ['low', 'D'],
  ['close', 'K'],
] as const;

const volumeFormat = new Intl.NumberFormat('tr-TR', { notation: 'compact', maximumFractionDigits: 1 });
const percentFormat = new Intl.NumberFormat('tr-TR', {
  style: 'percent',
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
  signDisplay: 'exceptZero',
});

/**
 * The open, high, low, close line above the chart. Written straight to the DOM on every crosshair move and tick:
 * prices never pass through React state.
 */
export class OhlcReadout {
  private readonly values = new Map<string, HTMLElement>();

  constructor(private readonly element: HTMLElement) {
    element.replaceChildren();
    for (const [key, label] of [...FIELDS, ['change', ''], ['volume', 'Hacim']] as const) {
      const cell = document.createElement('span');
      if (label) {
        const name = document.createElement('span');
        name.dataset.part = 'label';
        name.textContent = label;
        cell.append(name, ' ');
      }
      const valueElement = document.createElement('span');
      valueElement.dataset.part = key === 'volume' ? 'plain' : 'value';
      cell.append(valueElement);
      this.values.set(key, valueElement);
      element.append(cell);
    }
  }

  show(entry: { bar: Bar; previous: Bar | undefined } | null, digits: number): void {
    if (!entry) {
      this.element.hidden = true;
      return;
    }
    this.element.hidden = false;
    const { bar, previous } = entry;
    const price = new Intl.NumberFormat('tr-TR', {
      minimumFractionDigits: digits,
      maximumFractionDigits: digits,
    });
    for (const [key] of FIELDS) this.set(key, price.format(Number(bar[key])));
    const close = Number(bar.close);
    const base = previous ? Number(previous.close) : Number(bar.open);
    const change = close - base;
    const changeText = `${change > 0 ? '+' : ''}${price.format(change)}`;
    this.set('change', base === 0 ? changeText : `${changeText} (${percentFormat.format(change / base)})`);
    this.set('volume', volumeFormat.format(Number(bar.volume)));
    this.element.dataset.direction = change > 0 ? 'rise' : change < 0 ? 'fall' : 'flat';
  }

  private set(key: string, text: string): void {
    const target = this.values.get(key);
    if (target && target.textContent !== text) target.textContent = text;
  }
}
