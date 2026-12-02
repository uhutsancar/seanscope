import { notify } from '../../notices/noticeStore';
import type { PanelType } from '../panels/settings';
import { createDefaultLayout } from './defaultLayout';
import { planRestore, type RestorePlan, type SkippedPanel } from './restorePlan';
import type { LayoutShape } from './serialized';

const SKIP_REASONS: Record<SkippedPanel['reason'], string> = {
  unknownType: 'tanınmayan panel',
  invalidSettings: 'geçersiz ayar',
  limit: 'panel sınırı',
};

const FALLBACK_MESSAGES: Record<
  Exclude<Extract<RestorePlan, { kind: 'default' }>['reason'], 'empty'>,
  string
> = {
  schemaVersion: 'Kayıtlı yerleşim bu sürümle uyumlu değil; varsayılan yerleşim açıldı.',
  unreadable: 'Kayıtlı yerleşim okunamadı; varsayılan yerleşim açıldı.',
  allSkipped: 'Kayıtlı panellerin hiçbiri açılamadı; varsayılan yerleşim açıldı.',
};

/** The layout a view should mount, with the user told about anything that had to be dropped. */
export function resolveLayout(schemaVersion: number, raw: unknown): LayoutShape {
  const plan = planRestore(schemaVersion, raw);
  if (plan.skipped.length > 0) {
    const list = plan.skipped.map((panel) => `${panel.title} (${SKIP_REASONS[panel.reason]})`).join(', ');
    notify('warning', `${String(plan.skipped.length)} panel açılamadığı için atlandı: ${list}.`);
  }
  if (plan.kind === 'layout') return plan.layout;
  if (plan.reason !== 'empty') notify('warning', FALLBACK_MESSAGES[plan.reason]);
  return createDefaultLayout();
}

export function countPanels(layout: LayoutShape): Partial<Record<PanelType, number>> {
  const counts: Partial<Record<PanelType, number>> = {};
  for (const panel of Object.values(layout.panels)) {
    const type = panel.contentComponent as PanelType | undefined;
    if (type) counts[type] = (counts[type] ?? 0) + 1;
  }
  return counts;
}
