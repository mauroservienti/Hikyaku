import type { Role } from './session'

export interface NavigationItem {
  to: string
  label: string
  /** The lowest role that may open the page. */
  requires: Role
}

/** The pages of docs/design.md section 8, in menu order. */
export const navigation: NavigationItem[] = [
  { to: '/', label: 'Health', requires: 'reader' },
  { to: '/destinations', label: 'Destinations', requires: 'reader' },
  { to: '/rules', label: 'Rules', requires: 'reader' },
  { to: '/deliveries', label: 'Deliveries', requires: 'reader' },
  { to: '/audit-log', label: 'Audit log', requires: 'admin' },
]
