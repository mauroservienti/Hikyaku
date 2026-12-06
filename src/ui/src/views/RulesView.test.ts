import type { Rule } from '../api/rules'
import { fakeApi, mountPage } from '../testing/fakes'
import RuleEditView from './RuleEditView.vue'
import RulesView from './RulesView.vue'
import { webhook } from '../testing/fixtures'

const rule: Rule = {
  id: 'r1',
  destinationId: 'd1',
  enabled: true,
  eventTypes: ['MessageFailed', 'HeartbeatStopped'],
  endpointPattern: 'Sales.*',
  minimumSeverity: null,
  createdAt: '2026-03-01T00:00:00Z',
  updatedAt: '2026-03-01T00:00:00Z',
}

describe('rules list', () => {
  it('shows each rule with its destination name', async () => {
    const { api } = fakeApi({ '/api/destinations': [webhook], '/api/rules': [rule] })
    const { wrapper } = await mountPage(RulesView, '/rules', api, ['reader'])

    const row = wrapper.find('tbody tr').text()
    expect(row).toContain('Ops')
    expect(row).toContain('MessageFailed, HeartbeatStopped')
    expect(row).toContain('endpoint Sales.*')
    expect(wrapper.text()).not.toContain('New rule')
  })

  it('filters by the destination in the address', async () => {
    const { api, calls } = fakeApi({ '/api/destinations': [webhook], '/api/rules?destination=d1': [rule] })
    await mountPage(RulesView, '/rules?destination=d1', api, ['admin'])

    expect(calls.map((call) => call.path)).toContain('/api/rules?destination=d1')
  })
})

describe('rule page', () => {
  it('creates a rule for the destination in the address', async () => {
    const { api, calls } = fakeApi({ '/api/destinations': [webhook] }, { 'POST /api/rules': { ...rule, id: 'r2' } })
    const { wrapper, router } = await mountPage(RuleEditView, '/rules/new?destination=d1', api, ['admin'])

    await wrapper.find('input[value="MessageFailed"]').setValue(true)
    await wrapper.find('form').trigger('submit')
    await new Promise((resolve) => setTimeout(resolve))

    expect(calls.find((call) => call.method === 'POST')?.body).toEqual({
      destinationId: 'd1',
      enabled: true,
      eventTypes: ['MessageFailed'],
      endpointPattern: null,
      minimumSeverity: null,
    })
    expect(router.currentRoute.value.path).toBe('/rules/r2')
  })

  it('lets a writer edit but not delete', async () => {
    const { api } = fakeApi({ '/api/destinations': [webhook], '/api/rules/r1': rule })
    const { wrapper } = await mountPage(RuleEditView, '/rules/r1', api, ['writer'], { id: 'r1' })

    expect(wrapper.find('fieldset').attributes('disabled')).toBeUndefined()
    expect((wrapper.find('#endpoint-pattern').element as HTMLInputElement).value).toBe('Sales.*')
    expect(wrapper.text()).not.toContain('Delete')
  })
})
