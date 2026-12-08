import { emptyForm, toForm, toRequest, type Destination } from './destinations'

const stored: Destination = {
  id: 'd1',
  name: 'Ops',
  type: 'Webhook',
  enabled: true,
  includeExceptionText: false,
  payloadSchemaVersion: 1,
  url: 'https://receiver.example.com/••••',
  hasSigningSecret: true,
  headers: { 'X-Api-Key': '••••' },
  secretsReadable: true,
  createdAt: '2026-03-01T00:00:00Z',
  updatedAt: '2026-03-01T00:00:00Z',
}

describe('toRequest', () => {
  it('keeps every stored secret when the secret fields are left empty', () => {
    const request = toRequest(toForm(stored))

    expect(request.url).toBeNull()
    expect(request.signingSecret).toBeNull()
    expect(request.headers).toEqual({ 'X-Api-Key': null })
  })

  it('replaces the secrets that were typed in', () => {
    const form = toForm(stored)
    form.url = ' https://receiver.example.com/new '
    form.signingSecret = 'new-secret'
    form.headers[0]!.value = 'new-key'

    const request = toRequest(form)

    expect(request.url).toBe('https://receiver.example.com/new')
    expect(request.signingSecret).toBe('new-secret')
    expect(request.headers).toEqual({ 'X-Api-Key': 'new-key' })
  })

  it('removes the signing secret and headers on request', () => {
    const form = toForm(stored)
    form.removeSigningSecret = true
    form.headers = []

    const request = toRequest(form)

    expect(request.signingSecret).toBe('')
    expect(request.headers).toEqual({})
  })

  it('sends a new header with its value, even an empty one', () => {
    const form = emptyForm()
    form.type = 'Webhook'
    form.headers = [{ name: 'X-Team', value: '', stored: false }, { name: ' ', value: 'ignored', stored: false }]

    expect(toRequest(form).headers).toEqual({ 'X-Team': '' })
  })

  it('sends no webhook settings for Zapier', () => {
    const form = emptyForm()
    form.signingSecret = 'left over'
    form.headers = [{ name: 'X-Team', value: 'ops', stored: false }]

    const request = toRequest(form)

    expect(request.signingSecret).toBeNull()
    expect(request.headers).toBeNull()
  })
})
