import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef } from 'react';
import { primeInstruments } from '../catalog/instruments';
import { SymbolSearch } from '../catalog/SymbolSearch';
import { notify } from '../notices/noticeStore';
import { useLinkGroups } from '../workspace/linkGroups/linkGroupStore';
import { useWorkspaceSession } from '../workspace/session';
import styles from './TopBar.module.css';

const isTyping = (target: EventTarget | null) =>
  target instanceof HTMLElement &&
  (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName));

/** Ctrl+K anywhere, or "/" when not typing, jumps here; a pick goes to the focused panel's link group. */
export function GlobalSearch() {
  const input = useRef<HTMLInputElement>(null);
  const queryClient = useQueryClient();
  const group = useWorkspaceSession((state) =>
    state.activeLinkGroup === 'none' ? 'A' : state.activeLinkGroup,
  );
  const select = useLinkGroups((state) => state.select);

  useEffect(() => {
    const onKeyDown = (event: KeyboardEvent) => {
      const shortcut = (event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k';
      if (!shortcut && !(event.key === '/' && !isTyping(event.target))) return;
      event.preventDefault();
      input.current?.focus();
    };
    window.addEventListener('keydown', onKeyDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
    };
  }, []);

  return (
    <div className={styles.search}>
      <SymbolSearch
        id="global-symbol-search"
        label="Sembol ara"
        placeholder={`Sembol ara (${group} grubu)`}
        variant="overlay"
        shortcut="Ctrl K"
        inputRef={input}
        onPick={(instrument) => {
          primeInstruments(queryClient, [instrument]);
          select(group, instrument.id);
          notify('info', `${instrument.symbol}, ${group} grubuna gönderildi.`);
        }}
      />
    </div>
  );
}
