import { flushPromises } from '@vue/test-utils'
import { timeZone } from '../time'
import type { AuditLogEntry, Delivery, Page } from '../api/logs'
import { fakeApi, mountPage } from '../testing/fakes'
import { webhook } from '../testing/fixtures'
import App from '../App.vue'
import AuditLogView from './AuditLogView.vue'
import DeliveriesView from './DeliveriesView.vue'

const delivery: Delivery = {
  id: 7,
  recordedAt: '2026-03-01T12:00:00Z',
  notificationId: 'n1',
  destinationId: 'd1',
  eventType: 'MessageFailed',
  outcome: 'Rejected',
  attempt: 1,
  httpStatus: 404,
  durationMs: 120,
  errorCategory: 'ClientError',
  scheduledFor: null,
}

const now = new Date('2026-03-01T12:30:00Z')
const lastDay = `from=${encodeURIComponent('2026-02-28T12:30:00.000Z')}`

describe('deliveries page', () => {
  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(now)
    timeZone.value = 'utc'
  })
  afterEach(() => {
    vi.useRealTimers()
    timeZone.value = 'local'
  })

  it('shows the last 24 hours with destination names, and loads more', async () => {
    const { api, calls } = fakeApi({
      '/api/destinations': [webhook],
      [`/api/deliveries?${lastDay}`]: { entries: [delivery], next: 7 } satisfies Page<Delivery>,
      [`/api/deliveries?${lastDay}&before=7`]: { entries: [{ ...delivery, id: 6, outcome: 'Delivered', errorCategory: null }], next: null },
    })
    const { wrapper } = await mountPage(DeliveriesView, '/deliveries', api, ['reader'])

    expect(wrapper.find('tbody').text()).toContain('Ops')
    expect(wrapper.find('tbody').text()).toContain('Rejected (ClientError)')
    expect(wrapper.find('tbody time').text()).toMatch(/^12:00:00\sPM · 30 minutes ago$/)
    expect(wrapper.find('.results').text()).toContain('1 shown, more below')
    await wrapper.findAll('button').find((b) => b.text() === 'Load more')!.trigger('click')
    await flushPromises()

    expect(wrapper.findAll('tbody tr')).toHaveLength(2)
    expect(calls.map((call) => call.path)).toContain(`/api/deliveries?${lastDay}&before=7`)
    expect(wrapper.text()).not.toContain('Load more')
  })

  it('shows when a throttled delivery is scheduled to go out', async () => {
    const throttled: Delivery = { ...delivery, outcome: 'Throttled', httpStatus: null, durationMs: null, errorCategory: null, scheduledFor: '2026-03-01T12:05:00Z' }
    const { api } = fakeApi({ '/api/destinations': [webhook], [`/api/deliveries?${lastDay}`]: { entries: [throttled], next: null } satisfies Page<Delivery> })
    const { wrapper } = await mountPage(DeliveriesView, '/deliveries', api, ['reader'])

    expect(wrapper.find('tbody').text()).toMatch(/Throttled\s+until\s+\S/)
  })

  it('runs the query as soon as a filter changes, and keeps it in the URL', async () => {
    const { api, calls } = fakeApi({
      '/api/destinations': [webhook],
      [`/api/deliveries?${lastDay}`]: { entries: [], next: null },
      [`/api/deliveries?destination=d1&${lastDay}`]: { entries: [], next: null },
      '/api/deliveries?destination=d1&outcome=Exhausted': { entries: [], next: null },
    })
    const { wrapper, router } = await mountPage(DeliveriesView, '/deliveries', api, ['reader'])

    await wrapper.findAll('select')[0]!.setValue('d1')
    await flushPromises()
    await wrapper.findAll('select')[1]!.setValue('Exhausted')
    await flushPromises()
    await wrapper.findAll('select')[3]!.setValue('all')
    await flushPromises()

    expect(router.currentRoute.value.query).toEqual({ destination: 'd1', outcome: 'Exhausted', range: 'all' })
    expect(calls.map((call) => call.path).at(-1)).toBe('/api/deliveries?destination=d1&outcome=Exhausted')
  })

  it('opens a link with its filters and custom range', async () => {
    const from = '2026-02-01T00:00:00.000Z'
    const to = '2026-02-02T00:00:00.000Z'
    const { api, calls } = fakeApi({
      '/api/destinations': [webhook],
      [`/api/deliveries?outcome=Rejected&from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`]: { entries: [], next: null },
    })
    const { wrapper } = await mountPage(DeliveriesView, `/deliveries?outcome=Rejected&range=custom&from=${from}&to=${to}`, api, ['reader'])

    expect(calls.map((call) => call.path)).toContain(`/api/deliveries?outcome=Rejected&from=${encodeURIComponent(from)}&to=${encodeURIComponent(to)}`)
    expect((wrapper.findAll('select')[1]!.element as HTMLSelectElement).value).toBe('Rejected')
    const inputs = wrapper.findAll('input[type="datetime-local"]')
    expect(inputs.map((input) => (input.element as HTMLInputElement).value)).toEqual(['2026-02-01T00:00', '2026-02-02T00:00'])
  })

  it('highlights the rows a refresh brings in', async () => {
    const responses: Record<string, unknown> = {
      '/api/destinations': [webhook],
      [`/api/deliveries?${lastDay}`]: { entries: [delivery], next: null },
    }
    const { api } = fakeApi(responses)
    const { wrapper } = await mountPage(DeliveriesView, '/deliveries', api, ['reader'])

    responses[`/api/deliveries?${lastDay}`] = { entries: [{ ...delivery, id: 8 }, delivery], next: null }
    await wrapper.findAll('button').find((b) => b.text() === 'Refresh')!.trigger('click')
    await flushPromises()

    const rows = wrapper.findAll('tbody tr')
    expect(rows).toHaveLength(2)
    expect(rows[0]!.classes()).toContain('fresh')
    expect(rows[1]!.classes()).not.toContain('fresh')
  })
})

describe('audit log page', () => {
  it('shows who changed what, linking to what still exists', async () => {
    const entries: AuditLogEntry[] = [
      { id: 2, occurredAt: '2026-03-01T12:00:00Z', subjectId: 'user-1', subjectName: 'ada', action: 'Updated', entityType: 'Destination', entityId: 'd1', changedFields: ['name', 'url'] },
      { id: 1, occurredAt: '2026-03-01T11:00:00Z', subjectId: 'user-1', subjectName: 'ada', action: 'Deleted', entityType: 'Rule', entityId: 'r1', changedFields: [] },
    ]
    const { api } = fakeApi({ '/api/audit-log': { entries, next: null } })
    const { wrapper } = await mountPage(AuditLogView, '/audit-log', api, ['admin'])

    const rows = wrapper.findAll('tbody tr')
    expect(rows[0]!.text()).toContain('Updated Destination')
    expect(rows[0]!.text()).toContain('name, url')
    expect(rows[0]!.find('a').attributes('href')).toBe('/destinations/d1')
    expect(rows[1]!.find('a').exists()).toBe(false)
  })

  it('filters by destination or rule from the URL', async () => {
    const { api, calls } = fakeApi({
      '/api/audit-log?entityId=d1': { entries: [], next: null },
      '/api/audit-log?entityId=d2': { entries: [], next: null },
    })
    const { wrapper, router } = await mountPage(AuditLogView, '/audit-log?entityId=d1', api, ['admin'])

    expect((wrapper.find('input').element as HTMLInputElement).value).toBe('d1')
    await wrapper.find('input').setValue(' d2 ')
    await flushPromises()

    expect(router.currentRoute.value.query).toEqual({ entityId: 'd2' })
    expect(calls.map((call) => call.path)).toEqual(['/api/audit-log?entityId=d1', '/api/audit-log?entityId=d2'])
  })

  it('is only in the menu for admins', async () => {
    const { api } = fakeApi({})
    const writer = await mountPage(App, '/no-such-page', api, ['writer'])
    expect(writer.wrapper.find('nav').text()).not.toContain('Audit log')

    const admin = await mountPage(App, '/no-such-page', api, ['admin'])
    expect(admin.wrapper.find('nav').text()).toContain('Audit log')
  })
})
