<script setup lang="ts">
import { computed, inject } from 'vue'
import { RouterLink, RouterView } from 'vue-router'
import { navigation } from './navigation'
import { can, session } from './session'

const signOut = inject<() => void>('signOut', () => {})

const items = computed(() => navigation.filter((item) => can(item.requires)))
const noRole = computed(() => session.user !== undefined && !can('reader'))
</script>

<template>
  <header class="app-header">
    <RouterLink to="/" class="brand">Hikyaku</RouterLink>
    <nav class="app-nav" aria-label="Main">
      <RouterLink v-for="item in items" :key="item.to" :to="item.to">{{ item.label }}</RouterLink>
    </nav>
    <div v-if="session.authenticationEnabled && session.user" class="app-user">
      <span>{{ session.user.name }}</span>
      <button type="button" @click="signOut()">Sign out</button>
    </div>
  </header>
  <main class="app-main">
    <p v-if="noRole" class="error">
      You're signed in, but you don't have a Hikyaku role. Ask an administrator for the reader, writer or admin role.
    </p>
    <RouterView v-else />
  </main>
</template>
