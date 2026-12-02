import { useQueryClient } from '@tanstack/react-query';
import { useHubChannel } from '../api/hubChannel';
import { notify } from '../notices/noticeStore';
import { alertKeys, alertTriggeredSchema, DIRECTION_TEXT } from './api';

/** /hubs/alerts (plan-06 §1): a fired alert shows a toast and the alert list is refetched. */
export function useAlertChannel(): void {
  const queryClient = useQueryClient();
  const refresh = () => void queryClient.invalidateQueries({ queryKey: alertKeys.all });
  useHubChannel(
    '/hubs/alerts',
    {
      alertTriggered: (payload) => {
        const parsed = alertTriggeredSchema.safeParse(payload);
        if (parsed.success) {
          const { condition, threshold, price } = parsed.data;
          notify(
            'info',
            `Fiyat alarmı: ${threshold} eşiği ${DIRECTION_TEXT[condition]} kesildi (fiyat ${price}).`,
          );
        }
        refresh();
      },
    },
    refresh,
  );
}
