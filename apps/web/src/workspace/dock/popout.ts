import type { DockviewApi, DockviewGroupPanel } from 'dockview-react';
import { notify } from '../../notices/noticeStore';

/** A blank same-origin page Dockview opens and fills with the group (apps/web/public/popout.html). */
export const POPOUT_URL = '/popout.html';

export const POPUP_BLOCKED_MESSAGE =
  'Tarayıcı ayrı pencereyi engelledi; panel ana pencerede kaldı. Bu site için açılır pencerelere izin verip tekrar dene.';

// Dockview re-docks a group whose window never opened, so a refusal only needs to be explained.
export async function openPopout(api: DockviewApi, group: DockviewGroupPanel): Promise<void> {
  const opened = await api.addPopoutGroup(group, { popoutUrl: POPOUT_URL });
  if (!opened) notify('warning', POPUP_BLOCKED_MESSAGE);
}
