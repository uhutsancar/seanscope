import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useState, type KeyboardEvent } from 'react';
import { ApiError } from '../api/client';
import { navigate, paths } from '../app/router';
import { notify } from '../notices/noticeStore';
import { ConfirmDialog, PromptDialog } from '../ui/Dialog';
import { Icon } from '../ui/Icon';
import { Menu } from '../ui/Menu';
import { createWorkspace, deleteWorkspace, workspaceKeys, type WorkspaceSummary } from '../workspace/api';
import { useWorkspaceSession } from '../workspace/session';
import styles from './WorkspaceTabs.module.css';

const MAX_WORKSPACES = 10;
const NAME_MAX_LENGTH = 40;

const failure = (error: unknown) => {
  notify(
    'warning',
    error instanceof ApiError && error.problem.title ? error.problem.title : 'İşlem tamamlanamadı.',
  );
};

function useWorkspaceMutations() {
  const queryClient = useQueryClient();
  const refresh = () => queryClient.invalidateQueries({ queryKey: workspaceKeys.list });
  return {
    create: useMutation({
      mutationFn: createWorkspace,
      onSuccess: async (workspace) => {
        await refresh();
        navigate(paths.dashboard(workspace.id));
      },
      onError: failure,
    }),
    remove: useMutation({ mutationFn: deleteWorkspace, onSuccess: refresh, onError: failure }),
  };
}

interface WorkspaceTabsProps {
  workspaces: WorkspaceSummary[];
  activeId: string | null;
}

export function WorkspaceTabs({ workspaces, activeId }: WorkspaceTabsProps) {
  const { create, remove } = useWorkspaceMutations();
  const commands = useWorkspaceSession((state) => state.workspaceCommands);
  const [dialog, setDialog] = useState<'rename' | 'delete' | null>(null);
  const active = workspaces.find((workspace) => workspace.id === activeId);

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const index = workspaces.findIndex((workspace) => workspace.id === activeId);
    const next = { ArrowRight: index + 1, ArrowLeft: index - 1, Home: 0, End: workspaces.length - 1 }[
      event.key
    ];
    if (event.key === 'F2' && active) setDialog('rename');
    else if (event.key === 'Delete' && active && workspaces.length > 1) setDialog('delete');
    else if (next !== undefined && workspaces.length > 0) {
      const target = workspaces[(next + workspaces.length) % workspaces.length];
      if (target) {
        navigate(paths.dashboard(target.id));
        requestAnimationFrame(() => document.getElementById(`workspace-tab-${target.id}`)?.focus());
      }
    } else return;
    event.preventDefault();
  };

  const removeActive = () => {
    if (!active) return;
    const neighbour = workspaces.find((workspace) => workspace.id !== active.id);
    remove.mutate(active.id, {
      onSuccess: () => {
        if (neighbour) navigate(paths.dashboard(neighbour.id));
      },
    });
  };

  return (
    <nav className={styles.strip} aria-label="Çalışma alanları">
      <div role="tablist" aria-label="Çalışma alanları" className={styles.tabs} onKeyDown={onKeyDown}>
        {workspaces.map((workspace, index) => (
          <div
            key={workspace.id}
            className={styles.tabCell}
            data-active={workspace.id === activeId || undefined}
          >
            <button
              id={`workspace-tab-${workspace.id}`}
              type="button"
              role="tab"
              aria-selected={workspace.id === activeId}
              aria-controls="workspace-main"
              tabIndex={workspace.id === activeId ? 0 : -1}
              className={styles.tab}
              onClick={() => {
                navigate(paths.dashboard(workspace.id));
              }}
              onDoubleClick={() => {
                if (workspace.id === activeId) setDialog('rename');
              }}
            >
              <span className={styles.index}>{index + 1}</span>
              <span className={styles.name}>{workspace.name}</span>
            </button>
            {workspace.id === activeId && (
              <Menu
                label="Çalışma alanı işlemleri"
                triggerClassName={styles.more}
                items={[
                  {
                    label: 'Yeniden adlandır',
                    icon: 'pencil',
                    hint: 'F2',
                    disabled: !commands,
                    onSelect: () => {
                      setDialog('rename');
                    },
                  },
                  {
                    label: 'Varsayılan yerleşime dön',
                    icon: 'chart',
                    disabled: !commands,
                    onSelect: () => commands?.resetLayout(),
                  },
                  {
                    label: 'Çalışma alanını sil',
                    icon: 'trash',
                    disabled: workspaces.length < 2,
                    hint: workspaces.length < 2 ? 'Son çalışma alanı' : undefined,
                    onSelect: () => {
                      setDialog('delete');
                    },
                  },
                ]}
              >
                <Icon name="chevronDown" />
              </Menu>
            )}
          </div>
        ))}
      </div>
      <button
        type="button"
        className={styles.add}
        aria-label="Yeni çalışma alanı"
        title={
          workspaces.length >= MAX_WORKSPACES
            ? `En fazla ${String(MAX_WORKSPACES)} çalışma alanı`
            : 'Yeni çalışma alanı'
        }
        disabled={workspaces.length >= MAX_WORKSPACES || create.isPending}
        onClick={() => {
          create.mutate(`Çalışma alanı ${String(workspaces.length + 1)}`);
        }}
      >
        <Icon name="plus" />
      </button>
      {dialog === 'rename' && active && (
        <PromptDialog
          title="Çalışma alanını yeniden adlandır"
          label="Ad"
          initialValue={active.name}
          confirmLabel="Kaydet"
          maxLength={NAME_MAX_LENGTH}
          onConfirm={(name) => commands?.rename(name)}
          onClose={() => {
            setDialog(null);
          }}
        />
      )}
      {dialog === 'delete' && active && (
        <ConfirmDialog
          title="Çalışma alanını sil"
          message={`"${active.name}" ve içindeki panel yerleşimi silinecek. Takip listelerin etkilenmez.`}
          confirmLabel="Sil"
          onConfirm={removeActive}
          onClose={() => {
            setDialog(null);
          }}
        />
      )}
    </nav>
  );
}
