import { ApiError, createApi } from './http'

function respond(status: number, body?: unknown) {
  return vi.fn<typeof fetch>().mockResolvedValue(
    new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } }),
  )
}

describe('createApi', () => {
  it('sends the bearer token and no cookies', async () => {
    const fetch = respond(200, { ok: true })
    const api = createApi({ token: async () => 'token-1', onUnauthorized: () => {}, fetch })

    const result = await api.get<{ ok: boolean }>('/api/destinations')

    expect(result).toEqual({ ok: true })
    const [path, init] = fetch.mock.calls[0]!
    expect(path).toBe('/api/destinations')
    expect((init!.headers as Record<string, string>).Authorization).toBe('Bearer token-1')
    expect(init!.credentials).toBe('omit')
  })

  it('sends no Authorization header while authentication is disabled', async () => {
    const fetch = respond(200, [])
    const api = createApi({ token: async () => undefined, onUnauthorized: () => {}, fetch })

    await api.get('/api/destinations')

    expect((fetch.mock.calls[0]![1]!.headers as Record<string, string>).Authorization).toBeUndefined()
  })

  it('sends a JSON body', async () => {
    const fetch = respond(201, { id: '1' })
    const api = createApi({ token: async () => undefined, onUnauthorized: () => {}, fetch })

    await api.send('POST', '/api/rules', { enabled: true })

    const init = fetch.mock.calls[0]![1]!
    expect(init.method).toBe('POST')
    expect(init.body).toBe('{"enabled":true}')
    expect((init.headers as Record<string, string>)['Content-Type']).toBe('application/json')
  })

  it('signs in again when the token is refused', async () => {
    const onUnauthorized = vi.fn()
    const api = createApi({ token: async () => 'expired', onUnauthorized, fetch: respond(401) })

    await expect(api.get('/api/destinations')).rejects.toMatchObject({ status: 401 })
    expect(onUnauthorized).toHaveBeenCalledOnce()
  })

  it('reports validation problems by field', async () => {
    const api = createApi({
      token: async () => undefined,
      onUnauthorized: () => {},
      fetch: respond(400, { title: 'One or more validation errors occurred.', errors: { url: ['The URL must use HTTPS.'] } }),
    })

    const error = await api.send('POST', '/api/destinations', {}).catch((e: unknown) => e)

    expect(error).toBeInstanceOf(ApiError)
    expect((error as ApiError).errors).toEqual({ url: ['The URL must use HTTPS.'] })
  })

  it('explains a 403', async () => {
    const api = createApi({ token: async () => undefined, onUnauthorized: () => {}, fetch: vi.fn<typeof fetch>().mockResolvedValue(new Response(null, { status: 403 })) })

    await expect(api.get('/api/audit-log')).rejects.toThrow("You don't have a role that allows this.")
  })

  it('returns nothing for 204', async () => {
    const api = createApi({ token: async () => undefined, onUnauthorized: () => {}, fetch: vi.fn<typeof fetch>().mockResolvedValue(new Response(null, { status: 204 })) })

    await expect(api.send('DELETE', '/api/rules/1')).resolves.toBeUndefined()
  })
})
