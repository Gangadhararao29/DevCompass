<script setup lang="ts">
import { onMounted } from 'vue';
import { useSystemStore } from '../stores/systemStore';

const systemStore = useSystemStore();

onMounted(() => {
  if (!systemStore.health && !systemStore.loading) {
    void systemStore.loadHealth();
  }
});
</script>

<template>
  <section class="container-lg py-4">
    <h1 class="h3 mb-2">Settings &amp; Diagnostics</h1>
    <div class="card">
      <div class="card-body">
        <p class="text-body-secondary mb-2">
          Theme, tool path overrides, backups, import, and export will be added in Milestones 2–4.
        </p>
        <p v-if="systemStore.health" class="mb-0 small">
          Storage directory: <code>{{ systemStore.health.dataDirectory }}</code>
        </p>
      </div>
    </div>
  </section>
</template>
