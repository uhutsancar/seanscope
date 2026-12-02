import { z } from 'zod';

const CSRF_HEADER = 'X-CSRF-TOKEN';
const STATE_CHANGING_METHODS = new Set(['POST', 'PUT', 'PATCH', 'DELETE']);

// Loose: endpoint-specific extensions (e.g. `current` on a workspace version conflict) must survive parsing.
const problemSchema = z.looseObject({
  status: z.number().optional(),
  title: z.string().optional(),
  code: z.string().optional(),
  errors: z.record(z.string(), z.array(z.string())).optional(),
});

export type Problem = z.infer<typeof problemSchema>;

export class ApiError extends Error {
  readonly status: number;
  readonly problem: Problem;

  constructor(status: number, problem: Problem) {
    super(problem.title ?? `HTTP ${String(status)}`);
    this.name = 'ApiError';
    this.status = status;
    this.problem = problem;
  }

  get code(): string | undefined {
    return this.problem.code;
  }
}

const csrfSchema = z.object({ token: z.string().min(1) });
let csrfToken: Promise<string> | null = null;

/** Antiforgery tokens are bound to the signed-in user, so a new one is needed after login or logout. */
export function resetCsrfToken(): void {
  csrfToken = null;
}

function getCsrfToken(): Promise<string> {
  csrfToken ??= apiRequest('/api/auth/csrf', csrfSchema)
    .then((response) => response.token)
    .catch((error: unknown) => {
      csrfToken = null;
      throw error;
    });
  return csrfToken;
}

interface RequestOptions {
  method?: 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';
  body?: unknown;
  headers?: Record<string, string>;
  /** Lets a save started while the page unloads finish after the document is gone. */
  keepalive?: boolean;
  signal?: AbortSignal;
}

export async function apiRequest<T>(
  path: string,
  schema: z.ZodType<T>,
  options: RequestOptions = {},
): Promise<T> {
  const method = options.method ?? 'GET';
  const headers = new Headers({ ...options.headers, Accept: 'application/json' });
  if (options.body !== undefined) headers.set('Content-Type', 'application/json');
  if (STATE_CHANGING_METHODS.has(method)) headers.set(CSRF_HEADER, await getCsrfToken());

  const response = await fetch(path, {
    method,
    headers,
    credentials: 'same-origin',
    keepalive: options.keepalive,
    signal: options.signal,
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  });

  if (!response.ok) {
    const error = new ApiError(response.status, await readProblem(response));
    // A rejected token is stale (expired session or user switch); the next attempt fetches a fresh one.
    if (error.code === 'csrf_token_invalid') resetCsrfToken();
    throw error;
  }
  return schema.parse(response.status === 204 ? undefined : await response.json());
}

async function readProblem(response: Response): Promise<Problem> {
  const contentType = response.headers.get('Content-Type') ?? '';
  if (!contentType.includes('json')) return { status: response.status };
  const parsed = problemSchema.safeParse(await response.json());
  return parsed.success ? parsed.data : { status: response.status };
}
