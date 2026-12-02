import type { Column } from './AccountTable';

export const numeric = (label: string): Column => ({ label, numeric: true });

const timeFormat = new Intl.DateTimeFormat('tr-TR', {
  timeZone: 'Europe/Istanbul',
  day: '2-digit',
  month: '2-digit',
  hour: '2-digit',
  minute: '2-digit',
  second: '2-digit',
});

export const formatTime = (iso: string) => timeFormat.format(new Date(iso));

export const SIDE_LABELS = { buy: 'Al', sell: 'Sat' } as const;
