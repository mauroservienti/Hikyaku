import { flushPromises } from '@vue/test-utils'
import type { ErrorQueueEntry, HealthReport } from '../api/health'
import { fakeApi, mountPage } from '../testing/fakes'
import { healthyReport, webhook } from '../testing/fixtures'
import HealthView from './HealthView.vue'

const entry: ErrorQueueEntry = {
  id: 3,
  messageId: 'm1',
  kind: 'Delivery',
  messageType: 'Hikyaku.Messaging.ForwardNotification',
  movedAt: '2026-03-01T11:00:00Z',
  destinationId: 'd1',
  notificationId: 'n1',
  eventType: 'MessageFailed',
  subject: null,
  exceptionType: 'System.Net.Http.HttpRequestException',
  exceptionMessage: 'Connection refused',
  acknowledgedAt: null,
  acknowledgedBy: null,
}

function responses(report: HealthReport, entries: ErrorQueueEntry[] = []) {
  return {
    '/api/health-report': report,
    '/api/rules': [{ id: 'r1', destinationId: 'd1', enabled: true, eventTypes: ['MessageFailed'], endpointPattern: null, minimumSeverity: null, createdAt: '', updatedAt: '' }],
    '/api/destinations': [webhook],
    '/api/error-queue': { entries, next: null },
  }
}

describe('health page', () => {
  it('shows the overall status and each check', async () => {
    const { api } = fakeApi(responses(healthyReport))
    const { wrapper } = await mountPage(HealthView, '/', api, ['reader'])

    expect(wrapper.find('.overall').text()).toContain('Healthy')
    expect(wrapper.findAll('.check')).toHaveLength(6)
    expect(wrapper.text()).toContain('10 Delivered, 1 Rejected')
    expect(wrapper.find('.checklist').exists()).toBe(false)
  })

  it('shows why a check is degraded and what is left to set up', async () => {
    const report: HealthReport = {
      ...healthyReport,
      status: 'Degraded',
      serviceControl: { ...healthyReport.serviceControl, status: 'Degraded', description: 'No event from ServiceControl since 2026-03-01.', lastEventAt: null, lastEvents: {} },
    }
    const { api } = fakeApi(responses(report))
    const { wrapper } = await mountPage(HealthView, '/', api, ['reader'])

    expect(wrapper.find('.check-Degraded').text()).toContain('No event from ServiceControl')
    expect(wrapper.find('.checklist').text()).toContain('EnableExternalIntegrationsPublishing')
  })

  it('lets a writer acknowledge an error-queue entry', async () => {
    const { api, calls } = fakeApi(responses(healthyReport, [entry]))
    const { wrapper } = await mountPage(HealthView, '/', api, ['writer'])

    expect(wrapper.find('#error-queue').text()).toContain('Connection refused')
    expect(wrapper.find('#error-queue').text()).toContain('MessageFailed to Ops')
    await wrapper.findAll('button').find((b) => b.text() === 'Acknowledge')!.trigger('click')
    await flushPromises()

    expect(calls.some((call) => call.method === 'POST' && call.path === '/api/error-queue/3/acknowledge')).toBe(true)
    expect(wrapper.find('#error-queue').text()).toContain('Nothing to deal with')
  })

  it("doesn't offer acknowledging to a reader", async () => {
    const { api } = fakeApi(responses(healthyReport, [entry]))
    const { wrapper } = await mountPage(HealthView, '/', api, ['reader'])

    expect(wrapper.findAll('button').some((b) => b.text() === 'Acknowledge')).toBe(false)
  })
})
