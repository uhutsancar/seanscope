import { useQueryClient } from '@tanstack/react-query';
import { useHubChannel } from '../api/hubChannel';
import { paperKeys } from './api';

/**
 * /hubs/account (plan-04 §8). A message only says "something changed"; the account queries are refetched from the
 * database, never patched from the payload. After a reconnect everything is refetched.
 */
export function useAccountChannel(): void {
  const queryClient = useQueryClient();
  const refresh = () => void queryClient.invalidateQueries({ queryKey: paperKeys.all });
  useHubChannel('/hubs/account', { accountChanged: refresh }, refresh);
}
