import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { apiRequest } from '../api/client';

export const ALERT_CONDITIONS = ['crosses_above', 'crosses_below'] as const;
export const REARM_MODES = ['once', 'auto'] as const;
export type AlertCondition = (typeof ALERT_CONDITIONS)[number];
export type RearmMode = (typeof REARM_MODES)[number];

const alertSchema = z.object({
  id: z.string(),
  instrumentId: z.string(),
  feed: z.string(),
  condition: z.enum(ALERT_CONDITIONS),
  threshold: z.number(),
  state: z.enum(['armed', 'triggered', 'disabled']),
  cooldownSeconds: z.number(),
  rearm: z.enum(REARM_MODES),
  lastSide: z.enum(['above', 'below']).nullable(),
  lastTriggeredAt: z.string().nullable(),
  version: z.number(),
  createdAt: z.string(),
});
export type PriceAlert = z.infer<typeof alertSchema>;

export const alertTriggeredSchema = z.object({
  alertId: z.string(),
  instrumentId: z.string(),
  condition: z.enum(ALERT_CONDITIONS),
  threshold: z.string(),
  price: z.string(),
  triggeredAt: z.number(),
});

export interface NewAlert {
  instrumentId: string;
  condition: AlertCondition;
  threshold: number;
  rearm: RearmMode;
  cooldownSeconds: number;
}

export type AlertChange = Partial<
  Pick<PriceAlert, 'condition' | 'threshold' | 'rearm' | 'cooldownSeconds'>
> & {
  state?: 'armed' | 'disabled';
};

export const alertKeys = { all: ['alerts'] as const };

export const CONDITION_TEXT: Record<AlertCondition, string> = {
  crosses_above: 'Yukarı keserse',
  crosses_below: 'Aşağı keserse',
};

export const DIRECTION_TEXT: Record<AlertCondition, string> = {
  crosses_above: 'yukarı',
  crosses_below: 'aşağı',
};

export function useAlerts() {
  return useQuery({
    queryKey: alertKeys.all,
    queryFn: () => apiRequest('/api/alerts', z.array(alertSchema)),
  });
}

function useAlertMutation<T>(run: (input: T) => Promise<unknown>) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: run,
    onSettled: () => queryClient.invalidateQueries({ queryKey: alertKeys.all }),
  });
}

export const useCreateAlert = () =>
  useAlertMutation((alert: NewAlert) =>
    apiRequest('/api/alerts', alertSchema, { method: 'POST', body: alert }),
  );

export const useUpdateAlert = () =>
  useAlertMutation(({ id, change }: { id: string; change: AlertChange }) =>
    apiRequest(`/api/alerts/${encodeURIComponent(id)}`, alertSchema, { method: 'PUT', body: change }),
  );

export const useDeleteAlert = () =>
  useAlertMutation((id: string) =>
    apiRequest(`/api/alerts/${encodeURIComponent(id)}`, z.undefined(), { method: 'DELETE' }),
  );
