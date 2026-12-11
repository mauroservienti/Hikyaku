import { emptyForm, fromTimeSpan, toForm, toRequest, toTimeSpan, type Destination } from './destinations'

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
  rateLimit: null,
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

describe('rate limit', () => {
  it('keeps a stored limit when the form is saved unchanged', () => {
    const limited: Destination = { ...stored, rateLimit: { count: 20, window: '00:10:00', mode: 'Throttle', maxDelay: '1.00:00:00' } }

    expect(toRequest(toForm(limited)).rateLimit).toEqual({ count: 20, window: '00:10:00', mode: 'Throttle', maxDelay: '1.00:00:00' })
  })

  it('shows the window in the largest whole unit', () => {
    const form = toForm({ ...stored, rateLimit: { count: 5, window: '02:00:00', mode: 'Suppress', maxDelay: null } })

    expect([form.limitWindow, form.limitWindowUnit, form.limitMode, form.limitMaxDelayHours]).toEqual([2, 'hours', 'Suppress', ''])
  })

  it('leaves the mode and maximum delay to their defaults when they are not chosen', () => {
    const form = emptyForm()
    form.limited = true

    expect(toRequest(form).rateLimit).toEqual({ count: 20, window: '00:10:00', mode: null, maxDelay: null })
  })

  it('sends no maximum delay for a destination that suppresses', () => {
    const form = emptyForm()
    form.type = 'Zapier'
    form.limited = true
    form.limitMaxDelayHours = 2

    expect(toRequest(form).rateLimit?.maxDelay).toBeNull()
  })

  it('removes the limit when it is turned off', () => {
    const form = toForm({ ...stored, rateLimit: { count: 20, window: '00:10:00', mode: 'Throttle', maxDelay: '1.00:00:00' } })
    form.limited = false

    expect(toRequest(form).rateLimit).toBeNull()
  })

  it('converts durations to and from .NET TimeSpans', () => {
    expect([toTimeSpan(90), toTimeSpan(86400), toTimeSpan(97200)]).toEqual(['00:01:30', '1.00:00:00', '1.03:00:00'])
    expect([fromTimeSpan('00:01:30'), fromTimeSpan('1.03:00:00'), fromTimeSpan('00:00:05.5000000')]).toEqual([90, 97200, 5])
  })
})
