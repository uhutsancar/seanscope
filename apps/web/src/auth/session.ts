import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { z } from 'zod';
import { ApiError, apiRequest, resetCsrfToken } from '../api/client';
import { navigate, paths } from '../app/router';

const meSchema = z.object({ id: z.string(), email: z.string(), isAdmin: z.boolean().default(false) });

export type Me = z.infer<typeof meSchema>;
export interface Credentials {
  email: string;
  password: string;
}

const SIGN_IN_PATHS = { login: '/api/auth/login', register: '/api/auth/register' } as const;
export type AuthMode = keyof typeof SIGN_IN_PATHS;

const meQueryKey = ['me'] as const;

async function fetchMe(): Promise<Me | null> {
  try {
    return await apiRequest('/api/me', meSchema);
  } catch (error) {
    if (error instanceof ApiError && error.status === 401) return null;
    throw error;
  }
}

export function useMe() {
  return useQuery({ queryKey: meQueryKey, queryFn: fetchMe, staleTime: Infinity, retry: false });
}

export function useSignIn(mode: AuthMode) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (credentials: Credentials) =>
      apiRequest(SIGN_IN_PATHS[mode], meSchema, { method: 'POST', body: credentials }),
    onSuccess: (me) => {
      resetCsrfToken();
      queryClient.setQueryData(meQueryKey, me);
    },
  });
}

export function useLogout() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => apiRequest('/api/auth/logout', z.undefined(), { method: 'POST' }),
    onSettled: () => {
      resetCsrfToken();
      // Leave the dashboard first, so the signed-out state is not read as "send me to log in, then back here".
      navigate(paths.login, { replace: true });
      queryClient.setQueryData(meQueryKey, null);
    },
  });
}
