/** A failed API call, with the problem details the API returned, see RFC 9457. */
export class ApiError extends Error {
  readonly status: number
  /** Field name to messages, from a validation problem. */
  readonly errors: Record<string, string[]>

  constructor(status: number, message: string, errors: Record<string, string[]> = {}) {
    super(message)
    this.name = 'ApiError'
    this.status = status
    this.errors = errors
  }
}

export interface Api {
  get<T>(path: string): Promise<T>
  send<T>(method: 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown): Promise<T>
}

export interface ApiOptions {
  /** The access token to send, or undefined while authentication is disabled. */
  token: () => Promise<string | undefined>
  /** Called when the API refuses the token, to sign in again. */
  onUnauthorized: () => void
  fetch?: typeof fetch
}

/** Calls the API with the user's bearer token. The API takes no cookies (docs/design.md section 5.2). */
export function createApi(options: ApiOptions): Api {
  const fetchFn = options.fetch ?? globalThis.fetch.bind(globalThis)

  async function request<T>(method: string, path: string, body?: unknown): Promise<T> {
    const headers: Record<string, string> = { Accept: 'application/json' }
    const token = await options.token()
    if (token) {
      headers.Authorization = `Bearer ${token}`
    }
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json'
    }

    const response = await fetchFn(path, {
      method,
      headers,
      body: body === undefined ? undefined : JSON.stringify(body),
      credentials: 'omit',
    })

    if (response.status === 401) {
      options.onUnauthorized()
      throw new ApiError(401, 'Your session has expired. Signing in again.')
    }

    if (!response.ok) {
      throw await toError(response)
    }

    if (response.status === 204 || response.headers.get('Content-Length') === '0') {
      return undefined as T
    }

    const text = await response.text()
    return (text ? JSON.parse(text) : undefined) as T
  }

  return {
    get: (path) => request('GET', path),
    send: (method, path, body) => request(method, path, body),
  }
}

async function toError(response: Response): Promise<ApiError> {
  const fallback = response.status === 403 ? "You don't have a role that allows this." : `The request failed with status ${response.status}.`
  try {
    const problem = (await response.json()) as { title?: string; detail?: string; errors?: Record<string, string[]> }
    return new ApiError(response.status, problem.detail ?? problem.title ?? fallback, problem.errors ?? {})
  } catch {
    return new ApiError(response.status, fallback)
  }
}
