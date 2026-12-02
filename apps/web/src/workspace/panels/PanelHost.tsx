import { useMemo } from 'react';
import { EmptyState } from './PanelParts';
import { panelRegistry } from './registry';
import { isPanelType, parsePanelParams, type PanelParams, type PanelType } from './settings';
import { applyPatch } from './types';

interface PanelHostProps {
  type: unknown;
  panelId: string;
  title: string;
  rawParams: unknown;
  onParams: (params: PanelParams) => void;
}

/** Validates a panel's stored params once and renders its registered component; used by both views. */
export function PanelHost({ type, ...rest }: PanelHostProps) {
  if (!isPanelType(type)) return <EmptyState title="Bu panel türü desteklenmiyor" />;
  return <TypedPanel type={type} {...rest} />;
}

interface TypedPanelProps<T extends PanelType> {
  type: T;
  panelId: string;
  title: string;
  rawParams: unknown;
  onParams: (params: PanelParams<T>) => void;
}

function TypedPanel<T extends PanelType>({ type, panelId, title, rawParams, onParams }: TypedPanelProps<T>) {
  const params = useMemo(() => parsePanelParams(type, rawParams), [type, rawParams]);
  if (!params) return <EmptyState title="Panel ayarları okunamadı" />;
  const { component: Component } = panelRegistry[type];
  return (
    <Component
      panelId={panelId}
      title={title}
      params={params}
      update={(patch) => {
        onParams(applyPatch(params, patch));
      }}
    />
  );
}
