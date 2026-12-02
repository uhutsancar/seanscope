import { useState } from 'react';
import { ConfirmDialog, PromptDialog } from '../../ui/Dialog';
import { Icon } from '../../ui/Icon';
import { Menu } from '../../ui/Menu';
import { LinkGroupPicker } from '../linkGroups/LinkGroupPicker';
import { Spacer } from '../panels/PanelParts';
import type { LinkGroup } from '../panels/settings';
import styles from './Watchlist.module.css';
import { useWatchlistListActions, type Watchlist } from './watchlistApi';

const NAME_MAX_LENGTH = 40;

interface WatchlistToolbarProps {
  panelId: string;
  lists: Watchlist[];
  current: Watchlist | undefined;
  onSelectList: (listId: string) => void;
  linkGroup: LinkGroup;
  onLinkGroup: (group: LinkGroup) => void;
}

export function WatchlistToolbar({
  panelId,
  lists,
  current,
  onSelectList,
  linkGroup,
  onLinkGroup,
}: WatchlistToolbarProps) {
  const actions = useWatchlistListActions();
  const [dialog, setDialog] = useState<'create' | 'rename' | 'delete' | null>(null);
  const close = () => {
    setDialog(null);
  };

  return (
    <>
      <label className="visually-hidden" htmlFor={`${panelId}-list`}>
        Liste
      </label>
      <select
        id={`${panelId}-list`}
        className={styles.listSelect}
        value={current?.id ?? ''}
        onChange={(event) => {
          onSelectList(event.target.value);
        }}
      >
        {lists.map((list) => (
          <option key={list.id} value={list.id}>
            {list.name}
          </option>
        ))}
      </select>
      <Menu
        label="Liste işlemleri"
        items={[
          {
            label: 'Yeni liste',
            icon: 'plus',
            onSelect: () => {
              setDialog('create');
            },
          },
          {
            label: 'Yeniden adlandır',
            icon: 'pencil',
            disabled: !current,
            onSelect: () => {
              setDialog('rename');
            },
          },
          {
            label: 'Listeyi sil',
            icon: 'trash',
            disabled: lists.length < 2,
            hint: lists.length < 2 ? 'Son liste' : undefined,
            onSelect: () => {
              setDialog('delete');
            },
          },
        ]}
      >
        <Icon name="more" />
      </Menu>
      <Spacer />
      <LinkGroupPicker value={linkGroup} onChange={onLinkGroup} />
      {dialog === 'create' && (
        <PromptDialog
          title="Yeni takip listesi"
          label="Liste adı"
          initialValue=""
          confirmLabel="Oluştur"
          maxLength={NAME_MAX_LENGTH}
          onConfirm={(name) => {
            actions.create.mutate(name, {
              onSuccess: (list) => {
                onSelectList(list.id);
              },
            });
          }}
          onClose={close}
        />
      )}
      {dialog === 'rename' && current && (
        <PromptDialog
          title="Listeyi yeniden adlandır"
          label="Liste adı"
          initialValue={current.name}
          confirmLabel="Kaydet"
          maxLength={NAME_MAX_LENGTH}
          onConfirm={(name) => {
            actions.rename.mutate({ listId: current.id, name });
          }}
          onClose={close}
        />
      )}
      {dialog === 'delete' && current && (
        <ConfirmDialog
          title="Listeyi sil"
          message={`"${current.name}" ve içindeki ${String(current.items.length)} sembol silinecek.`}
          confirmLabel="Sil"
          onConfirm={() => {
            actions.destroy.mutate(current.id);
          }}
          onClose={close}
        />
      )}
    </>
  );
}
