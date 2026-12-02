import { useState } from 'react';
import { SymbolSearch } from '../../catalog/SymbolSearch';
import { useLinkGroups } from '../linkGroups/linkGroupStore';
import { useFeedSurface } from '../../live/feedStatus';
import { DataStatus, EmptyState, PanelFrame } from '../panels/PanelParts';
import type { PanelProps } from '../panels/types';
import { moveItem } from './reorder';
import styles from './Watchlist.module.css';
import { useWatchlistItemActions, useWatchlists } from './watchlistApi';
import { WatchlistTable } from './WatchlistTable';
import { WatchlistToolbar } from './WatchlistToolbar';

export function WatchlistPanel({ panelId, title, params, update }: PanelProps<'watchlist'>) {
  const lists = useWatchlists();
  const actions = useWatchlistItemActions();
  const { linkGroup } = params;
  const grouped = useLinkGroups((state) => (linkGroup === 'none' ? null : state.linkGroups[linkGroup]));
  const select = useLinkGroups((state) => state.select);
  // An unlinked list has nowhere to send a symbol, so the choice only marks the row.
  const [localPick, setLocalPick] = useState<string | null>(null);
  const current = lists.data?.find((list) => list.id === params.settings.watchlistId) ?? lists.data?.[0];

  return (
    <PanelFrame
      label={current ? `${title}: ${current.name}` : title}
      toolbar={
        <WatchlistToolbar
          panelId={panelId}
          lists={lists.data ?? []}
          current={current}
          onSelectList={(watchlistId) => {
            update({ settings: { watchlistId } });
          }}
          linkGroup={linkGroup}
          onLinkGroup={(next) => {
            update({ linkGroup: next });
          }}
        />
      }
    >
      <div className={styles.layout}>
        <div className={styles.adder}>
          <SymbolSearch
            id={`${panelId}-add`}
            label="Listeye sembol ekle"
            placeholder="Sembol ekle…"
            variant="inline"
            onPick={(instrument) => {
              if (current) actions.add.mutate({ listId: current.id, instrumentId: instrument.id });
            }}
          />
        </div>
        {lists.isPending && (
          <div className={styles.skeleton} aria-busy="true" aria-label="Liste yükleniyor">
            <span />
            <span />
            <span />
          </div>
        )}
        {lists.isError && <EmptyState title="Liste yüklenemedi">Sayfayı yenileyip tekrar dene.</EmptyState>}
        {current?.items.length === 0 && (
          <EmptyState title="Liste boş">
            Yukarıdaki alana sembol ya da şirket adı yaz, Enter ile ekle.
          </EmptyState>
        )}
        {current && current.items.length > 0 && (
          <p className={styles.listStatus}>
            <FeedStatusLine />
          </p>
        )}
        {current && current.items.length > 0 && (
          <WatchlistTable
            listId={current.id}
            listName={current.name}
            items={current.items}
            selectedId={linkGroup === 'none' ? localPick : grouped}
            onChoose={(instrument) => {
              if (linkGroup === 'none') setLocalPick(instrument.id);
              else select(linkGroup, instrument.id);
            }}
            onRemove={(instrument) => {
              actions.remove.mutate({ listId: current.id, instrumentId: instrument.id });
            }}
            onMove={(from, to) => {
              actions.reorder.mutate({ ...current, items: moveItem(current.items, from, to) });
            }}
          />
        )}
      </div>
    </PanelFrame>
  );
}

function FeedStatusLine() {
  const { status, label } = useFeedSurface();
  return <DataStatus label={label} status={status} />;
}
