<script setup lang="ts">
import { computed } from 'vue'

const props = defineProps<{ errors: Record<string, string[]>; field: string }>()

// The API names fields in PascalCase, the UI in camelCase
const messages = computed(() =>
  Object.entries(props.errors)
    .filter(([name]) => name.toLowerCase() === props.field.toLowerCase())
    .flatMap(([, list]) => list),
)
</script>

<template>
  <p v-for="message in messages" :key="message" class="error field-error">{{ message }}</p>
</template>
