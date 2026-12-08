import { can, hasRole, setSession } from './session'

describe('hasRole', () => {
  it.each([
    [['reader'], 'reader', true],
    [['reader'], 'writer', false],
    [['writer'], 'reader', true],
    [['writer'], 'admin', false],
    [['admin'], 'writer', true],
    [[], 'reader', false],
    [['operator'], 'reader', false],
  ] as const)('%j has %s: %s', (userRoles, required, expected) => {
    expect(hasRole(userRoles, required)).toBe(expected)
  })
})

describe('can', () => {
  it("follows the signed-in user's roles", () => {
    setSession(true, { subjectId: 'user-1', name: 'ada', roles: ['writer'] })

    expect(can('writer')).toBe(true)
    expect(can('admin')).toBe(false)
  })
})
