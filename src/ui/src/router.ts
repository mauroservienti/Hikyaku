import { createRouter, createWebHistory, type RouteRecordRaw, type Router } from 'vue-router'
import AuditLogView from './views/AuditLogView.vue'
import DeliveriesView from './views/DeliveriesView.vue'
import DestinationEditView from './views/DestinationEditView.vue'
import DestinationsView from './views/DestinationsView.vue'
import HealthView from './views/HealthView.vue'
import NotFoundView from './views/NotFoundView.vue'
import RuleEditView from './views/RuleEditView.vue'
import RulesView from './views/RulesView.vue'

/** The pages of docs/design.md section 8. Health is the landing page. */
export const routes: RouteRecordRaw[] = [
  { path: '/', name: 'health', component: HealthView, meta: { title: 'Health' } },
  { path: '/destinations', name: 'destinations', component: DestinationsView, meta: { title: 'Destinations' } },
  { path: '/destinations/new', name: 'new-destination', component: DestinationEditView, meta: { title: 'New destination' } },
  { path: '/destinations/:id', name: 'destination', component: DestinationEditView, props: true, meta: { title: 'Destination' } },
  { path: '/rules', name: 'rules', component: RulesView, meta: { title: 'Rules' } },
  { path: '/rules/new', name: 'new-rule', component: RuleEditView, meta: { title: 'New rule' } },
  { path: '/rules/:id', name: 'rule', component: RuleEditView, props: true, meta: { title: 'Rule' } },
  { path: '/deliveries', name: 'deliveries', component: DeliveriesView, meta: { title: 'Deliveries' } },
  { path: '/audit-log', name: 'audit-log', component: AuditLogView, meta: { title: 'Audit log' } },
  { path: '/:path(.*)*', name: 'not-found', component: NotFoundView, meta: { title: 'Not found' } },
]

/**
 * The browser router. It reads the address when it's created, so create it after the address changes for good: once
 * the sign-in callback has put back the page the user came from.
 */
export function createAppRouter(): Router {
  const router = createRouter({
    history: createWebHistory(),
    routes,
  })

  router.afterEach((to) => {
    const title = to.meta.title as string | undefined
    document.title = title ? `${title} · Hikyaku` : 'Hikyaku'
  })

  return router
}
