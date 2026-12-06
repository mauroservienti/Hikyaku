import { age, formatTime, formatTimestamp, fromInput, resolveRange, timeZone, toInput } from './time'

const now = new Date('2026-12-06T15:30:00Z') // a Sunday

describe('timestamps', () => {
  beforeEach(() => (timeZone.value = 'utc'))
  afterEach(() => (timeZone.value = 'local'))

  it('shows the time alone for today, with how long ago', () => {
    const { text } = formatTimestamp('2026-12-06T15:26:00Z', now)
    expect(text).toMatch(/^3:26:00\sPM · 4 minutes ago$/)
  })

  it('names yesterday and the weekdays of the past week', () => {
    expect(formatTimestamp('2026-12-05T09:00:00Z', now).text).toMatch(/^yesterday 9:00:00\sAM · /)
    expect(formatTimestamp('2026-12-02T09:00:00Z', now).text).toMatch(/^Wednesday 9:00:00\sAM · 4 days ago$/)
  })

  it('shows the full date beyond a week', () => {
    expect(formatTimestamp('2026-11-20T09:00:00Z', now).text).toContain('2026')
  })

  it('has local time and UTC in the title', () => {
    const { title } = formatTimestamp('2026-12-06T15:26:00Z', now)
    expect(title).toContain('local time')
    expect(title).toMatch(/3:26:00\sPM UTC$/)
  })

  it('marks full timestamps as UTC', () => {
    expect(formatTime('2026-12-06T15:26:00Z')).toMatch(/UTC$/)
    expect(formatTime(null)).toBe('')
  })

  it('reads datetime inputs in UTC', () => {
    expect(fromInput('2026-12-06T08:00')).toBe('2026-12-06T08:00:00.000Z')
    expect(toInput('2026-12-06T08:00:00Z')).toBe('2026-12-06T08:00')
  })
})

describe('ages', () => {
  it('rounds down to the largest unit', () => {
    expect(age(new Date(now.getTime() - 5_000), now)).toBe('just now')
    expect(age(new Date(now.getTime() - 30_000), now)).toBe('30 seconds ago')
    expect(age(new Date(now.getTime() - 90 * 60_000), now)).toBe('1 hour ago')
    expect(age(new Date(now.getTime() - 3 * 86_400_000), now)).toBe('3 days ago')
  })
})

describe('time ranges', () => {
  beforeEach(() => (timeZone.value = 'utc'))
  afterEach(() => (timeZone.value = 'local'))

  it('slides relative ranges from now', () => {
    expect(resolveRange('6h', now)).toEqual({ from: '2026-12-06T09:30:00.000Z', to: '' })
    expect(resolveRange('7d', now)).toEqual({ from: '2026-11-29T15:30:00.000Z', to: '' })
  })

  it('starts days at midnight in the chosen time zone', () => {
    expect(resolveRange('today', now)).toEqual({ from: '2026-12-06T00:00:00.000Z', to: '' })
    expect(resolveRange('yesterday', now)).toEqual({ from: '2026-12-05T00:00:00.000Z', to: '2026-12-06T00:00:00.000Z' })
  })

  it('passes a custom range through and drops the filter for all', () => {
    const custom = { from: '2026-12-01T00:00:00.000Z', to: '2026-12-02T00:00:00.000Z' }
    expect(resolveRange('custom', now, custom)).toEqual(custom)
    expect(resolveRange('all', now)).toEqual({ from: '', to: '' })
  })

  it('round-trips datetime inputs in local time', () => {
    timeZone.value = 'local'
    expect(fromInput(toInput('2026-12-06T08:00:00.000Z'))).toBe('2026-12-06T08:00:00.000Z')
  })
})
