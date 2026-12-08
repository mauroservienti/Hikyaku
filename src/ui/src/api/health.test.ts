import { describeCounts, setupChecklist, type HealthReport } from './health'
import { healthyReport } from '../testing/fixtures'


describe('setupChecklist', () => {
  it('is complete for a working installation', () => {
    expect(setupChecklist(healthyReport, 1, 1).every((item) => item.done)).toBe(true)
  })

  it('points a new installation at what is missing', () => {
    const fresh: HealthReport = { ...healthyReport, serviceControl: { ...healthyReport.serviceControl, lastEventAt: null, lastEvents: {} } }

    const missing = setupChecklist(fresh, 0, 0).filter((item) => !item.done)

    expect(missing.map((item) => item.label)).toEqual([
      'Hikyaku receives events from ServiceControl',
      'There is a destination',
      'An enabled rule sends events to a destination',
    ])
    expect(missing[0]!.hint).toContain('EnableExternalIntegrationsPublishing')
  })
})

describe('describeCounts', () => {
  it('lists the counts by outcome', () => {
    expect(describeCounts({ Delivered: 10, Rejected: 1 })).toBe('10 Delivered, 1 Rejected')
    expect(describeCounts({})).toBe('none')
  })
})
