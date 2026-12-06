import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import DestinationEditView from './views/DestinationEditView.vue'
import DestinationsView from './views/DestinationsView.vue'
import HealthView from './views/HealthView.vue'
import NotFoundView from './views/NotFoundView.vue'

/** The pages of docs/design.md section 8. Health is the landing page. */
export const routes: RouteRecordRaw[] = [
  { path: '/', name: 'health', component: HealthView, meta: { title: 'Health' } },
  { path: '/destinations', name: 'destinations', component: DestinationsView, meta: { title: 'Destinations' } },
  { path: '/destinations/new', name: 'new-destination', component: DestinationEditView, meta: { title: 'New destination' } },
  { path: '/destinations/:id', name: 'destination', component: DestinationEditView, props: true, meta: { title: 'Destination' } },
  { path: '/:path(.*)*', name: 'not-found', component: NotFoundView, meta: { title: 'Not found' } },
]

export const router = createRouter({
  history: createWebHistory(),
  routes,
})

router.afterEach((to) => {
  const title = to.meta.title as string | undefined
  document.title = title ? `${title} · Hikyaku` : 'Hikyaku'
})
