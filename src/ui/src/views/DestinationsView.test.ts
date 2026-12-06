import type { Destination } from '../api/destinations'
import { fakeApi, mountPage } from '../testing/fakes'
import DestinationEditView from './DestinationEditView.vue'
import DestinationsView from './DestinationsView.vue'

export const webhook: Destination = {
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

describe('destinations list', () => {
  it('lists destinations with masked URLs', async () => {
    const { api } = fakeApi({ '/api/destinations': [webhook] })
    const { wrapper } = await mountPage(DestinationsView, '/destinations', api, ['reader'])

    expect(wrapper.find('tbody').text()).toContain('Ops')
    expect(wrapper.find('tbody').text()).toContain('https://receiver.example.com/••••')
  })

  it.each([
    ['writer', false],
    ['admin', true],
  ] as const)('lets a %s create one: %s', async (role, allowed) => {
    const { api } = fakeApi({ '/api/destinations': [] })
    const { wrapper } = await mountPage(DestinationsView, '/destinations', api, [role])

    expect(wrapper.text().includes('New destination')).toBe(allowed)
  })
})

describe('destination page', () => {
  async function open(role: 'reader' | 'writer' | 'admin', sent: Record<string, unknown> = {}) {
    const fake = fakeApi({ '/api/destinations/d1': webhook }, sent)
    const page = await mountPage(DestinationEditView, '/destinations/d1', fake.api, [role], { id: 'd1' })
    return { ...page, calls: fake.calls }
  }

  it('is read-only for a reader', async () => {
    const { wrapper } = await open('reader')

    expect(wrapper.find('fieldset').attributes('disabled')).toBeDefined()
    expect(wrapper.text()).not.toContain('Send a test notification')
    expect(wrapper.text()).not.toContain('Delete')
  })

  it('keeps the stored secrets when a writer saves without typing them', async () => {
    const { wrapper, calls } = await open('writer', { 'PUT /api/destinations/d1': webhook })

    await wrapper.find('#name').setValue('Operations')
    await wrapper.find('form').trigger('submit')

    const put = calls.find((call) => call.method === 'PUT')
    expect(put?.body).toMatchObject({ name: 'Operations', url: null, signingSecret: null, headers: { 'X-Api-Key': null } })
    expect(wrapper.text()).toContain('Saved')
    expect(wrapper.text()).not.toContain('Delete')
  })

  it('shows what the test notification got back', async () => {
    const { wrapper } = await open('writer', {
      'POST /api/destinations/d1/test': { notificationId: 'n1', outcome: 'Rejected', httpStatus: 404, errorCategory: 'ClientError', durationMs: 87 },
    })

    await wrapper.findAll('button').find((b) => b.text() === 'Send a test notification')!.trigger('click')
    await new Promise((resolve) => setTimeout(resolve))

    expect(wrapper.text()).toContain('Rejected: HTTP 404 (ClientError), 87 ms')
  })

  it('asks an admin to confirm a delete', async () => {
    const { wrapper, calls, router } = await open('admin', { 'DELETE /api/destinations/d1': undefined })

    await wrapper.findAll('button').find((b) => b.text() === 'Delete…')!.trigger('click')
    expect(calls.some((call) => call.method === 'DELETE')).toBe(false)
    await wrapper.findAll('button').find((b) => b.text() === 'Delete Ops')!.trigger('click')
    await new Promise((resolve) => setTimeout(resolve))

    expect(calls.some((call) => call.method === 'DELETE' && call.path === '/api/destinations/d1')).toBe(true)
    expect(router.currentRoute.value.path).toBe('/destinations')
  })
})
