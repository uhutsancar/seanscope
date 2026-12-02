import type { ReactNode } from 'react';
import { useInstrument } from '../../../catalog/instruments';
import styles from '../AccountPanels.module.css';
import { EmptyState } from '../PanelParts';

export interface Column {
  label: string;
  numeric?: boolean;
}

interface AccountTableProps {
  caption: string;
  columns: Column[];
  empty: string;
  emptyHint?: string;
  rows: number;
  loading: boolean;
  failed: boolean;
  children: ReactNode;
}

export function AccountTable({
  caption,
  columns,
  empty,
  emptyHint = 'Sanal işlemler burada listelenir.',
  rows,
  loading,
  failed,
  children,
}: AccountTableProps) {
  return (
    <div className={styles.scroller}>
      <table className={styles.table}>
        <caption className="visually-hidden">{caption}</caption>
        <thead>
          <tr>
            {columns.map((column) => (
              <th key={column.label} scope="col" className={column.numeric ? styles.numeric : undefined}>
                {column.label}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>{children}</tbody>
      </table>
      {rows === 0 &&
        (loading ? (
          <EmptyState title="Yükleniyor…" />
        ) : failed ? (
          <EmptyState title="Bilgi alınamadı">Bağlantı gelince yeniden denenecek.</EmptyState>
        ) : (
          <EmptyState title={empty}>{emptyHint}</EmptyState>
        ))}
    </div>
  );
}

export function Cell({ children, isNumeric = false }: { children: ReactNode; isNumeric?: boolean }) {
  return <td className={isNumeric ? styles.numeric : undefined}>{children}</td>;
}

export function SymbolCell({ instrumentId }: { instrumentId: string }) {
  const instrument = useInstrument(instrumentId).data;
  return (
    <th scope="row" className={styles.symbol}>
      {instrument?.symbol ?? '…'}
    </th>
  );
}
