import { useState } from 'react';
import { navigate, paths } from '../app/router';
import { useLogout, type Me } from '../auth/session';
import { DataSourcesDialog } from '../providers/DataSourcesDialog';
import { Menu } from '../ui/Menu';
import { setTheme, useTheme } from '../ui/theme';
import styles from './TopBar.module.css';

export function UserMenu({ me }: { me: Me }) {
  const logout = useLogout();
  const theme = useTheme();
  const [sources, setSources] = useState(false);
  return (
    <>
      <Menu
        label={`Hesap menüsü: ${me.email}`}
        align="end"
        triggerClassName={styles.user}
        items={[
          {
            label: theme === 'dark' ? 'Açık temaya geç' : 'Koyu temaya geç',
            icon: theme === 'dark' ? 'sun' : 'moon',
            onSelect: () => {
              setTheme(theme === 'dark' ? 'light' : 'dark');
            },
          },
          {
            label: 'Veri kaynakları',
            icon: 'info',
            onSelect: () => {
              setSources(true);
            },
          },
          {
            label: 'Ana sayfa',
            icon: 'list',
            onSelect: () => {
              navigate(paths.home);
            },
          },
          {
            label: 'Çıkış yap',
            icon: 'close',
            disabled: logout.isPending,
            onSelect: () => {
              logout.mutate();
            },
          },
        ]}
      >
        <span className={styles.userEmail}>{me.email}</span>
        <svg viewBox="0 0 16 16" width="14" height="14" aria-hidden="true" focusable="false">
          <path d="M4 6l4 4 4-4" fill="none" stroke="currentColor" strokeWidth="1.5" strokeLinecap="round" />
        </svg>
      </Menu>
      {sources && (
        <DataSourcesDialog
          isAdmin={me.isAdmin}
          onClose={() => {
            setSources(false);
          }}
        />
      )}
    </>
  );
}
