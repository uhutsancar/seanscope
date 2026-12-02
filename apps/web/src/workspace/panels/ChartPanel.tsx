import { useInstrument } from '../../catalog/instruments';
import { BackfillButton } from '../../providers/BackfillButton';
import { useMarketFeedName } from '../../providers/api';
import { LinkGroupPicker } from '../linkGroups/LinkGroupPicker';
import { usePanelInstrument } from '../linkGroups/usePanelInstrument';
import { ChartTypePicker } from './chart/ChartTypePicker';
import { LiveChart } from './chart/LiveChart';
import { SampledPriceChart } from './chart/SampledPriceChart';
import { InstrumentIdentity, PanelFrame, Segmented, Spacer } from './PanelParts';
import { INTERVALS, type LinkGroup } from './settings';
import type { PanelProps } from './types';

export function ChartPanel({ panelId, title, params, update }: PanelProps<'chart'>) {
  const { linkGroup, settings } = params;
  const binding = usePanelInstrument(linkGroup, settings.instrumentId, (instrumentId) => {
    update({ settings: { instrumentId } });
  });
  const instrument = useInstrument(binding.instrumentId);
  const feed = useMarketFeedName(instrument.data?.market);
  const changeGroup = (next: LinkGroup) => {
    const result = binding.changeGroup(next);
    update({ linkGroup: result.linkGroup, settings: { instrumentId: result.ownInstrumentId } });
  };

  return (
    <PanelFrame
      label={instrument.data ? `${title}: ${instrument.data.symbol}, ${settings.interval}` : title}
      toolbar={
        <>
          <InstrumentIdentity instrumentId={binding.instrumentId} />
          <Spacer />
          <Segmented
            legend="Periyot"
            name={`interval-${panelId}`}
            options={INTERVALS}
            value={settings.interval}
            onChange={(interval) => {
              update({ settings: { interval } });
            }}
          />
          <ChartTypePicker
            value={settings.chartType}
            onChange={(chartType) => {
              update({ settings: { chartType } });
            }}
          />
          {feed === 'alpaca-iex' && binding.instrumentId !== null && (
            <BackfillButton instrumentId={binding.instrumentId} interval={settings.interval} />
          )}
          <LinkGroupPicker value={linkGroup} onChange={changeGroup} />
        </>
      }
    >
      {feed === 'apinoktam-snapshot' && binding.instrumentId !== null ? (
        <SampledPriceChart instrumentId={binding.instrumentId} symbol={instrument.data?.symbol} />
      ) : (
        <LiveChart
          instrumentId={binding.instrumentId}
          symbol={instrument.data?.symbol}
          market={instrument.data?.market}
          interval={settings.interval}
          chartType={settings.chartType}
        />
      )}
    </PanelFrame>
  );
}
