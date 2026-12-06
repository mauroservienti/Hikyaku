import { flushPromises } from '@vue/test-utils'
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
}

describe('deliveries page', () => {
  it('shows deliveries with destination names and loads more', async () => {
    const { api, calls } = fakeApi({
      '/api/destinations': [webhook],
      '/api/deliveries': { entries: [delivery], next: 7 } satisfies Page<Delivery>,
      '/api/deliveries?before=7': { entries: [{ ...delivery, id: 6, outcome: 'Delivered', errorCategory: null }], next: null },
    })
    const { wrapper } = await mountPage(DeliveriesView, '/deliveries', api, ['reader'])

    expect(wrapper.find('tbody').text()).toContain('Ops')
    expect(wrapper.find('tbody').text()).toContain('Rejected (ClientError)')
    await wrapper.findAll('button').find((b) => b.text() === 'Load more')!.trigger('click')
    await flushPromises()

    expect(wrapper.findAll('tbody tr')).toHaveLength(2)
    expect(calls.map((call) => call.path)).toContain('/api/deliveries?before=7')
    expect(wrapper.text()).not.toContain('Load more')
  })

  it('sends the filters', async () => {
    const { api, calls } = fakeApi({
      '/api/destinations': [webhook],
      '/api/deliveries': { entries: [], next: null },
      '/api/deliveries?destination=d1&outcome=Exhausted': { entries: [], next: null },
    })
    const { wrapper } = await mountPage(DeliveriesView, '/deliveries', api, ['reader'])

    await wrapper.findAll('select')[0]!.setValue('d1')
    await wrapper.findAll('select')[1]!.setValue('Exhausted')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(calls.map((call) => call.path)).toContain('/api/deliveries?destination=d1&outcome=Exhausted')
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

  it('is only in the menu for admins', async () => {
    const { api } = fakeApi({})
    const writer = await mountPage(App, '/no-such-page', api, ['writer'])
    expect(writer.wrapper.find('nav').text()).not.toContain('Audit log')

    const admin = await mountPage(App, '/no-such-page', api, ['admin'])
    expect(admin.wrapper.find('nav').text()).toContain('Audit log')
  })
})
