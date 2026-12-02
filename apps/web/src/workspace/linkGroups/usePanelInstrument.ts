import type { LinkGroup } from '../panels/settings';
import { useLinkGroups } from './linkGroupStore';

interface InstrumentBinding {
  instrumentId: string | null;
  /** Sends a symbol to every panel of the group, or keeps it on this panel when it is unlinked. */
  choose: (instrumentId: string) => void;
  /** Joining a group adopts its symbol (or seeds an empty group); leaving keeps the symbol on screen. */
  changeGroup: (next: LinkGroup) => { linkGroup: LinkGroup; ownInstrumentId: string | null };
}

export function usePanelInstrument(
  linkGroup: LinkGroup,
  ownInstrumentId: string | null,
  setOwnInstrumentId: (instrumentId: string) => void,
): InstrumentBinding {
  const grouped = useLinkGroups((state) => (linkGroup === 'none' ? null : state.linkGroups[linkGroup]));
  const select = useLinkGroups((state) => state.select);
  const instrumentId = linkGroup === 'none' ? ownInstrumentId : grouped;

  return {
    instrumentId,
    choose: (id) => {
      if (linkGroup === 'none') setOwnInstrumentId(id);
      else select(linkGroup, id);
    },
    changeGroup: (next) => {
      if (next !== 'none' && useLinkGroups.getState().linkGroups[next] === null && instrumentId !== null) {
        select(next, instrumentId);
      }
      return { linkGroup: next, ownInstrumentId: next === 'none' ? instrumentId : ownInstrumentId };
    },
  };
}
