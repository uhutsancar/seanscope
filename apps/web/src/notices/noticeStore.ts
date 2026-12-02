import { create } from 'zustand';

export type NoticeTone = 'info' | 'warning';

export interface Notice {
  id: number;
  tone: NoticeTone;
  message: string;
}

const INFO_LIFETIME_MS = 6000;
const MAX_NOTICES = 4;

interface NoticeState {
  notices: Notice[];
  push: (tone: NoticeTone, message: string) => void;
  dismiss: (id: number) => void;
}

let nextId = 1;

// Information fades on its own; warnings stay until dismissed because they ask the user to notice a fallback.
export const useNotices = create<NoticeState>()((set, get) => ({
  notices: [],
  push: (tone, message) => {
    const id = nextId++;
    set({
      notices: [...get().notices.filter((n) => n.message !== message), { id, tone, message }].slice(
        -MAX_NOTICES,
      ),
    });
    if (tone === 'info') {
      window.setTimeout(() => {
        get().dismiss(id);
      }, INFO_LIFETIME_MS);
    }
  },
  dismiss: (id) => {
    set({ notices: get().notices.filter((notice) => notice.id !== id) });
  },
}));

export const notify = (tone: NoticeTone, message: string) => {
  useNotices.getState().push(tone, message);
};
