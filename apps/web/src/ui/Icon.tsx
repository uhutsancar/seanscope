import { cx } from './cx';
import styles from './Icon.module.css';

// One 16px grid, 1.5px stroke, round joins: every glyph is drawn for this app, not taken from a set.
const PATHS = {
  list: 'M5.5 4h8M5.5 8h8M5.5 12h8M2.5 4h.01M2.5 8h.01M2.5 12h.01',
  chart: 'M2 13.5h12M3.5 11V7.5M6.5 11V4.5M9.5 11V6M12.5 11V3',
  ticket: 'M3 2.5h10v11H3zM5.5 5.5h5M5.5 8h5M5.5 10.5h2.5',
  info: 'M8 14A6 6 0 1 0 8 2a6 6 0 0 0 0 12ZM8 7.25V11M8 5h.01',
  orders: 'M3 3.5h10M3 8h5M3 12.5h4.5M11.5 14a2.75 2.75 0 1 0 0-5.5 2.75 2.75 0 0 0 0 5.5ZM11.5 10v1.25l.9.6',
  fills: 'M2.5 5.5h10L10 3M13.5 10.5h-10L6 13',
  positions: 'M2.5 13.5V9M6.5 13.5V6M10.5 13.5V8M14 13.5H2',
  balance: 'M2.5 4.5h11v8h-11zM2.5 7h11M10.5 10h1',
  plus: 'M8 3v10M3 8h10',
  close: 'M4 4l8 8M12 4l-8 8',
  search: 'M7 12A5 5 0 1 0 7 2a5 5 0 0 0 0 10ZM14 14l-3.5-3.5',
  popout: 'M9 2.5h4.5V7M13.5 2.5 7.5 8.5M11.5 9.5v4h-9v-9h4',
  popin: 'M13.5 2.5 8.5 7.5M8.5 4v3.5H12M11.5 9.5v4h-9v-9h4',
  maximize: 'M2.5 6V2.5H6M10 2.5h3.5V6M13.5 10v3.5H10M6 13.5H2.5V10',
  chevronDown: 'M4 6l4 4 4-4',
  grip: 'M6 4h.01M10 4h.01M6 8h.01M10 8h.01M6 12h.01M10 12h.01',
  more: 'M3.5 8h.01M8 8h.01M12.5 8h.01',
  sun: 'M8 11a3 3 0 1 0 0-6 3 3 0 0 0 0 6ZM8 1.5v1.25M8 13.25v1.25M1.5 8h1.25M13.25 8h1.25M3.4 3.4l.9.9M11.7 11.7l.9.9M3.4 12.6l.9-.9M11.7 4.3l.9-.9',
  moon: 'M13.5 9.5A5.75 5.75 0 0 1 6.5 2.5a5.75 5.75 0 1 0 7 7Z',
  pencil: 'M10.5 2.5l3 3L6 13H3v-3l7.5-7.5Z',
  bell: 'M4 11.5V7a4 4 0 0 1 8 0v4.5l1 1H3l1-1ZM6.5 14h3',
  trash: 'M3 4.5h10M6.5 4.5V3h3v1.5M4.5 4.5l.5 9h6l.5-9',
  arrowUp: 'M8 13V3M4 7l4-4 4 4',
  candles: 'M5 2v12M3.5 4.5h3v6h-3zM11 3v10M9.5 5.5h3v4.5h-3z',
  bars: 'M5 2.5v11M3 5h2M5 10.5h2M11 3.5v10M9 6.5h2M11 11h2',
  line: 'M2 12l3.5-4.5 3 2.5L14 3.5',
  area: 'M2 12l3.5-4.5 3 2.5L14 3.5V13.5H2Z',
  arrowDown: 'M8 3v10M4 9l4 4 4-4',
} as const;

export type IconName = keyof typeof PATHS;

interface IconProps {
  name: IconName;
  className?: string;
}

export function Icon({ name, className }: IconProps) {
  return (
    <svg className={cx(styles.icon, className)} viewBox="0 0 16 16" aria-hidden="true" focusable="false">
      <path d={PATHS[name]} />
    </svg>
  );
}
