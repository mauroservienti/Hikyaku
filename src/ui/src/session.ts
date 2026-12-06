import { reactive, readonly } from 'vue'

/** ServiceControl's roles, each including the ones before it (docs/design.md section 5.3). */
export const roles = ['reader', 'writer', 'admin'] as const
export type Role = (typeof roles)[number]

/** <c>GET /api/me</c>. */
export interface CurrentUser {
  subjectId: string
  name: string
  roles: Role[]
}

/** True when <paramref name="userRoles"/> include <paramref name="required"/> or a higher role. */
export function hasRole(userRoles: readonly string[], required: Role): boolean {
  const needed = roles.indexOf(required)
  return userRoles.some((role) => roles.indexOf(role as Role) >= needed)
}

const state = reactive({
  authenticationEnabled: false,
  user: undefined as CurrentUser | undefined,
})

/** Who is signed in. The UI hides what the user's role can't do; the API enforces it regardless. */
export const session = readonly(state)

export function setSession(authenticationEnabled: boolean, user: CurrentUser) {
  state.authenticationEnabled = authenticationEnabled
  state.user = user
}

/** True when the signed-in user has <paramref name="required"/> or a higher role. */
export function can(required: Role): boolean {
  return hasRole(state.user?.roles ?? [], required)
}
