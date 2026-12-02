import { useEffect, useState } from 'react';
import { useInstrument } from '../../catalog/instruments';
import { useTickRules } from '../../paper/api';
import { useDraftStore } from '../../paper/draftStore';
import { formatQuantity, parseDecimal, priceText, stepPrice, tickFor } from '../../paper/money';
import { LinkGroupPicker } from '../linkGroups/LinkGroupPicker';
import { usePanelInstrument } from '../linkGroups/usePanelInstrument';
import { OrderConfirmDialog } from './order/OrderConfirmDialog';
import { OrderTicketForm } from './order/OrderTicketForm';
import { blankDraft, checkTicket, editDraft, isDirty, type Draft } from './order/ticket';
import { useOrderSubmission } from './order/useOrderSubmission';
import { InstrumentIdentity, PanelFrame, Spacer } from './PanelParts';
import type { LinkGroup } from './settings';
import type { PanelProps } from './types';

const SIDE_TEXT = { buy: 'alış', sell: 'satış' } as const;

export function OrderEntryPanel({ panelId, title, params, update }: PanelProps<'orderEntry'>) {
  const binding = usePanelInstrument(params.linkGroup, params.settings.instrumentId, (instrumentId) => {
    update({ settings: { instrumentId } });
  });
  const instrument = useInstrument(binding.instrumentId).data;
  const rules = useTickRules().data;
  const [draft, setDraft] = useState(() => blankDraft(binding.instrumentId));
  const [notice, setNotice] = useState<string | null>(null);
  const [status, setStatus] = useState<string | null>(null);
  const [appliedDraft, setAppliedDraft] = useState(0);
  const [confirming, setConfirming] = useState(false);
  const submission = useOrderSubmission();
  const pending = useDraftStore((state) => state.pending);
  const { showTicket, hideTicket, take } = useDraftStore.getState();

  // A ticket half-filled for one symbol must never be sent for another: the draft is dropped, not carried over.
  if (draft.instrumentId !== binding.instrumentId) {
    setDraft(blankDraft(binding.instrumentId));
    setNotice(isDirty(draft) ? 'Sembol değişti, taslak temizlendi.' : null);
    setStatus(null);
  } else if (
    pending &&
    pending.id !== appliedDraft &&
    pending.instrumentId === binding.instrumentId &&
    rules &&
    instrument
  ) {
    const tick = tickFor(rules, instrument.market, pending.price);
    setAppliedDraft(pending.id);
    setDraft(
      editDraft(blankDraft(binding.instrumentId), {
        side: pending.side,
        price: priceText(pending.price, tick),
      }),
    );
    setStatus(null);
    setNotice(
      `Grafikten limit ${SIDE_TEXT[pending.side]} taslağı: ${priceText(pending.pickedPrice, null)} seçildi, ` +
        `fiyat adımına göre ${priceText(pending.price, tick)} olarak yuvarlandı. Emir gönderilmedi.`,
    );
  }

  useEffect(() => {
    showTicket(panelId, binding.instrumentId);
  }, [showTicket, panelId, binding.instrumentId]);
  useEffect(
    () => () => {
      hideTicket(panelId);
    },
    [hideTicket, panelId],
  );
  useEffect(() => {
    if (appliedDraft > 0) take(appliedDraft);
  }, [take, appliedDraft]);

  const check = checkTicket(draft, instrument?.market, rules);
  const tick =
    rules && instrument && check.price !== null ? tickFor(rules, instrument.market, check.price) : null;
  const edit = (patch: Partial<Omit<Draft, 'idempotencyKey'>>) => {
    setDraft(editDraft(draft, patch));
    setNotice(null);
    setStatus(null);
  };
  const step = (direction: 1 | -1) => {
    if (!rules || !instrument) return;
    const current = parseDecimal(draft.price);
    if (current === null) return;
    const next = stepPrice(rules, instrument.market, current, direction);
    edit({ price: priceText(next, tickFor(rules, instrument.market, next)) });
  };
  const confirm = async () => {
    if (!check.request) return;
    const result = await submission.submit(check.request, draft.idempotencyKey);
    if (result.phase !== 'accepted') return;
    setConfirming(false);
    submission.reset();
    setDraft(blankDraft(binding.instrumentId));
    setNotice(null);
    setStatus(
      `Emir alındı: ${formatQuantity(result.order.quantity)} adet ${SIDE_TEXT[result.order.side]}, durum açık.`,
    );
  };
  const changeGroup = (next: LinkGroup) => {
    const result = binding.changeGroup(next);
    update({ linkGroup: result.linkGroup, settings: { instrumentId: result.ownInstrumentId } });
  };

  return (
    <PanelFrame
      label={instrument ? `${title}: ${instrument.symbol}` : title}
      toolbar={
        <>
          <InstrumentIdentity instrumentId={binding.instrumentId} />
          <Spacer />
          <LinkGroupPicker value={params.linkGroup} onChange={changeGroup} />
        </>
      }
    >
      <OrderTicketForm
        draft={draft}
        check={check}
        instrument={instrument}
        tickLabel={tick === null ? null : priceText(tick, tick)}
        notice={notice}
        status={status}
        edit={edit}
        stepPrice={step}
        onReview={() => {
          setConfirming(true);
        }}
        fieldId={(name) => `${panelId}-${name}`}
      />
      {confirming && instrument && check.request && (
        <OrderConfirmDialog
          instrument={instrument}
          request={check.request}
          state={submission.state}
          onConfirm={() => void confirm()}
          onClose={() => {
            setConfirming(false);
            submission.reset();
          }}
        />
      )}
    </PanelFrame>
  );
}
