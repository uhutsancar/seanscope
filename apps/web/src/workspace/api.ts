import { useQuery } from '@tanstack/react-query';
import { z } from 'zod';
import { ApiError, apiRequest } from '../api/client';
import { LAYOUT_SCHEMA_VERSION, type LayoutShape } from './layout/serialized';

const workspaceSummarySchema = z.object({
  id: z.string(),
  name: z.string(),
  position: z.number(),
  version: z.number(),
  updatedAt: z.string(),
});
export type WorkspaceSummary = z.infer<typeof workspaceSummarySchema>;

const workspaceSchema = workspaceSummarySchema.extend({
  layoutSchemaVersion: z.number(),
  layout: z.unknown().nullable(),
});
export type Workspace = z.infer<typeof workspaceSchema>;

export const workspaceKeys = {
  list: ['workspaces'] as const,
  detail: (id: string) => ['workspace', id] as const,
};

const CONFLICT_CODE = 'workspace_version_conflict';

export function useWorkspaces() {
  return useQuery({
    queryKey: workspaceKeys.list,
    queryFn: () => apiRequest('/api/workspaces', z.array(workspaceSummarySchema)),
    staleTime: Infinity,
  });
}

/**
 * Read fresh every time a workspace is opened and never refetched behind the open view: the view owns the
 * layout from then on, and its saves carry the version this read returned.
 */
export function useWorkspace(id: string | null) {
  return useQuery({
    queryKey: workspaceKeys.detail(id ?? ''),
    queryFn: () => apiRequest(`/api/workspaces/${id ?? ''}`, workspaceSchema),
    enabled: id !== null,
    staleTime: Infinity,
    gcTime: 0,
    refetchOnReconnect: false,
  });
}

export interface WorkspaceChange {
  name?: string;
  layout?: LayoutShape;
}

export type SaveResult = { kind: 'saved'; workspace: Workspace } | { kind: 'conflict'; current: Workspace };

export async function saveWorkspace(
  id: string,
  change: WorkspaceChange,
  version: number,
  options: { keepalive?: boolean } = {},
): Promise<SaveResult> {
  const body = {
    ...(change.name !== undefined && { name: change.name }),
    ...(change.layout !== undefined && { layoutSchemaVersion: LAYOUT_SCHEMA_VERSION, layout: change.layout }),
  };
  try {
    const workspace = await apiRequest(`/api/workspaces/${id}`, workspaceSchema, {
      method: 'PUT',
      body,
      headers: { 'If-Match': String(version) },
      keepalive: options.keepalive,
    });
    return { kind: 'saved', workspace };
  } catch (error) {
    const current =
      error instanceof ApiError && error.code === CONFLICT_CODE ? error.problem.current : undefined;
    const parsed = workspaceSchema.safeParse(current);
    if (parsed.success) return { kind: 'conflict', current: parsed.data };
    throw error;
  }
}

export const createWorkspace = (name: string) =>
  apiRequest('/api/workspaces', workspaceSchema, { method: 'POST', body: { name } });

export const deleteWorkspace = (id: string) =>
  apiRequest(`/api/workspaces/${id}`, z.undefined(), { method: 'DELETE' });
