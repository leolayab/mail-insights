/** Error from the API, with the ProblemDetails title/detail when there is one. */
export class ApiError extends Error {
  readonly status: number;
  readonly body: unknown;

  constructor(status: number, message: string, body: unknown) {
    super(message);
    this.status = status;
    this.body = body;
  }
}

export type Query = Record<string, string | number | undefined | null>;

export function withQuery(path: string, query?: Query): string {
  const params = new URLSearchParams();
  for (const [key, value] of Object.entries(query ?? {})) {
    if (value !== undefined && value !== null && value !== '') params.set(key, String(value));
  }
  const text = params.toString();
  return text ? `${path}?${text}` : path;
}

async function parse(response: Response): Promise<unknown> {
  if (response.status === 204) return undefined;
  const type = response.headers.get('content-type') ?? '';
  return type.includes('json') ? response.json() : response.text();
}

function messageOf(status: number, body: unknown): string {
  if (body && typeof body === 'object') {
    const problem = body as { title?: string; detail?: string; errors?: Record<string, string[]> };
    const fieldErrors = problem.errors ? Object.values(problem.errors).flat().join(' ') : '';
    return [problem.detail, fieldErrors].filter(Boolean).join(' ') || problem.title || `Request failed (${status})`;
  }
  return `Request failed (${status})`;
}

/** Sent on every write; the API refuses POST/PATCH without it (cross-site request protection). */
export const CLIENT_HEADER = 'X-MailInsights-Client';

export async function request<T>(method: string, path: string, options: { query?: Query; body?: unknown; signal?: AbortSignal } = {}): Promise<T> {
  const response = await fetch(withQuery(path, options.query), {
    method,
    signal: options.signal,
    headers: {
      Accept: 'application/json',
      ...(options.body === undefined ? {} : { 'Content-Type': 'application/json' }),
      ...(method === 'GET' ? {} : { [CLIENT_HEADER]: 'dashboard' }),
    },
    body: options.body === undefined ? undefined : JSON.stringify(options.body),
  });
  const body = await parse(response);
  if (!response.ok) throw new ApiError(response.status, messageOf(response.status, body), body);
  return body as T;
}

export const apiGet = <T>(path: string, query?: Query, signal?: AbortSignal) => request<T>('GET', path, { query, signal });
