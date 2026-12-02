import { Icon } from '../../../ui/Icon';
import picker from '../../../ui/Picker.module.css';
import { CHART_TYPES } from '../settings';
import type { ChartType } from './priceSeries';

const CHART_TYPE_LABELS: Record<ChartType, string> = {
  candles: 'Mum',
  hollow: 'İçi boş mum',
  bars: 'Çubuk',
  line: 'Çizgi',
  area: 'Alan',
};

const ICONS = { candles: 'candles', hollow: 'candles', bars: 'bars', line: 'line', area: 'area' } as const;

const isChartType = (value: string): value is ChartType => (CHART_TYPES as readonly string[]).includes(value);

export function ChartTypePicker({
  value,
  onChange,
}: {
  value: ChartType;
  onChange: (type: ChartType) => void;
}) {
  return (
    <span className={picker.picker}>
      <Icon name={ICONS[value]} />
      <span className={picker.pickerLabel}>{CHART_TYPE_LABELS[value]}</span>
      <Icon name="chevronDown" className={picker.chevron} />
      <select
        className={picker.select}
        aria-label="Grafik tipi"
        value={value}
        onChange={(event) => {
          if (isChartType(event.target.value)) onChange(event.target.value);
        }}
      >
        {CHART_TYPES.map((type) => (
          <option key={type} value={type}>
            {CHART_TYPE_LABELS[type]}
          </option>
        ))}
      </select>
    </span>
  );
}
