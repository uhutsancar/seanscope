import { create } from 'zustand';
import type { OrderSide } from './api';

/** A limit ticket prepared from the chart. It fills a form; it never sends anything on its own. */
export interface ChartDraft {
  id: number;
  instrumentId: string;
  side: OrderSide;
  price: number;
  /** The price under the pointer before it was snapped to the tick, shown so the rounding is visible. */
  pickedPrice: number;
}

interface DraftState {
  pending: ChartDraft | null;
  /** Which instrument each mounted order ticket shows, so the chart knows whether anyone can take a draft. */
  tickets: Record<string, string | null>;
  showTicket: (panelId: string, instrumentId: string | null) => void;
  hideTicket: (panelId: string) => void;
  send: (draft: Omit<ChartDraft, 'id'>) => boolean;
  take: (id: number) => void;
}

let nextId = 1;

export const useDraftStore = create<DraftState>()((set, get) => ({
  pending: null,
  tickets: {},
  showTicket: (panelId, instrumentId) => {
    set({ tickets: { ...get().tickets, [panelId]: instrumentId } });
  },
  hideTicket: (panelId) => {
    set({ tickets: Object.fromEntries(Object.entries(get().tickets).filter(([id]) => id !== panelId)) });
  },
  send: (draft) => {
    if (!Object.values(get().tickets).includes(draft.instrumentId)) return false;
    set({ pending: { ...draft, id: nextId++ } });
    return true;
  },
  take: (id) => {
    if (get().pending?.id === id) set({ pending: null });
  },
}));
