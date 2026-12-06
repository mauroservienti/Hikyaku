import { describeFilter, emptyRuleForm, toRuleRequest } from './rules'

describe('toRuleRequest', () => {
  it('sends empty filters as null, meaning any', () => {
    const form = emptyRuleForm('d1')
    form.eventTypes = ['MessageFailed']
    form.endpointPattern = '  '

    expect(toRuleRequest(form)).toEqual({ destinationId: 'd1', enabled: true, eventTypes: ['MessageFailed'], endpointPattern: null, minimumSeverity: null })
  })

  it('keeps the event types in a stable order', () => {
    const form = emptyRuleForm('d1')
    form.eventTypes = ['HeartbeatStopped', 'MessageFailed']

    expect(toRuleRequest(form).eventTypes).toEqual(['MessageFailed', 'HeartbeatStopped'])
  })
})

describe('describeFilter', () => {
  it.each([
    [{ endpointPattern: null, minimumSeverity: null }, 'any endpoint'],
    [{ endpointPattern: 'Sales.*', minimumSeverity: 'Warning' }, 'endpoint Sales.*, Warning or worse'],
  ] as const)('%j', (rule, expected) => {
    expect(describeFilter(rule)).toBe(expected)
  })
})
