<script setup lang="ts">
defineProps<{ message: string }>()
</script>

<template>
  <main class="app-main">
    <h1>Hikyaku can't start</h1>
    <p class="error">{{ message }}</p>
  </main>
</template>
