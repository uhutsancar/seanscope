import type { ReactNode } from 'react';
import { useInstrument } from '../../catalog/instruments';
import { directionOf, EMPTY_VALUE, formatPrice, formatVolume, type Direction } from '../../live/format';
import { useLatestBar } from '../../live/latestBar';
import { surfaceLabel } from '../../live/messages';
import { useLiveQuote } from '../../live/quoteStore';
import { LinkGroupPicker } from '../linkGroups/LinkGroupPicker';
import { usePanelInstrument } from '../linkGroups/usePanelInstrument';
import styles from './InstrumentDetailPanel.module.css';
import { DataStatus, EmptyState, InstrumentIdentity, PanelFrame, Spacer } from './PanelParts';
import type { LinkGroup } from './settings';
import type { PanelProps } from './types';

const MARKET_NAMES = { BIST: 'Borsa İstanbul', US: 'ABD' } as const;

export function InstrumentDetailPanel({ title, params, update }: PanelProps<'instrumentDetail'>) {
  const binding = usePanelInstrument(params.linkGroup, params.settings.instrumentId, (instrumentId) => {
    update({ settings: { instrumentId } });
  });
  const instrument = useInstrument(binding.instrumentId);
  const changeGroup = (next: LinkGroup) => {
    const result = binding.changeGroup(next);
    update({ linkGroup: result.linkGroup, settings: { instrumentId: result.ownInstrumentId } });
  };
  const data = instrument.data;

  return (
    <PanelFrame
      label={data ? `${title}: ${data.symbol}` : title}
      toolbar={
        <>
          <InstrumentIdentity instrumentId={binding.instrumentId} />
          <Spacer />
          <LinkGroupPicker value={params.linkGroup} onChange={changeGroup} />
        </>
      }
    >
      {data ? (
        <dl className={styles.facts}>
          <Fact label="Kod" className={styles.mono}>
            {data.code}
          </Fact>
          <Fact label="Piyasa">{MARKET_NAMES[data.market]}</Fact>
          <Fact label="Para birimi" className={styles.mono}>
            {data.currency}
          </Fact>
          <LiveFacts instrumentId={data.id} market={data.market} />
        </dl>
      ) : (
        <EmptyState title="Sembol seçilmedi">Listeden bir satır seç ya da üst çubuktan ara.</EmptyState>
      )}
    </PanelFrame>
  );
}

const percentFormat = new Intl.NumberFormat('tr-TR', {
  style: 'percent',
  minimumFractionDigits: 2,
  maximumFractionDigits: 2,
  signDisplay: 'exceptZero',
});

/** Quote fields from the live quote, the day's range and volume from the open daily bar. */
function LiveFacts({ instrumentId, market }: { instrumentId: string; market: string }) {
  const { quote, status } = useLiveQuote(instrumentId, market);
  const day = useLatestBar(instrumentId, '1d');
  const change = quote?.changePct;
  return (
    <>
      <Fact label="Veri durumu">
        <DataStatus label={surfaceLabel(quote?.feed, status)} status={status} />
      </Fact>
      <Fact label="Son fiyat" className={styles.number}>
        {formatPrice(quote?.last)}
      </Fact>
      <Fact label="Değişim" className={styles.number} direction={directionOf(change)}>
        {change === null || change === undefined ? EMPTY_VALUE : percentFormat.format(Number(change) / 100)}
      </Fact>
      <Fact label="Alış" className={styles.number}>
        {formatPrice(quote?.bid)}
      </Fact>
      <Fact label="Satış" className={styles.number}>
        {formatPrice(quote?.ask)}
      </Fact>
      <Fact label="Gün içi en yüksek" className={styles.number}>
        {formatPrice(day?.high)}
      </Fact>
      <Fact label="Gün içi en düşük" className={styles.number}>
        {formatPrice(day?.low)}
      </Fact>
      <Fact label="Hacim" className={styles.number}>
        {formatVolume(day?.volume)}
      </Fact>
    </>
  );
}

function Fact({
  label,
  className,
  direction,
  children,
}: {
  label: string;
  className?: string | undefined;
  direction?: Direction;
  children: ReactNode;
}) {
  return (
    <div className={styles.row}>
      <dt>{label}</dt>
      <dd className={className} data-direction={direction}>
        {children}
      </dd>
    </div>
  );
}
