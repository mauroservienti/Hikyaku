import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import HealthView from './views/HealthView.vue'
import NotFoundView from './views/NotFoundView.vue'

/** The pages of docs/design.md section 8. Health is the landing page. */
export const routes: RouteRecordRaw[] = [
  { path: '/', name: 'health', component: HealthView, meta: { title: 'Health' } },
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
