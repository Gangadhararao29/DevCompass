<script setup lang="ts">
import { onMounted } from 'vue';
import { RouterView } from 'vue-router';
import AppNavbar from './components/AppNavbar.vue';
import CommandApprovalDialog from './components/CommandApprovalDialog.vue';
import SearchModal from './components/SearchModal.vue';
import { useCompassStore } from './stores/compassStore';
import { useRunsStore } from './stores/runsStore';

const compassStore = useCompassStore();
const runsStore = useRunsStore();

onMounted(() => {
  void compassStore.loadAll();
  void runsStore.refreshRuns();
});
</script>

<template>
  <a href="#main-content" class="visually-hidden-focusable position-absolute top-0 start-0 m-2 btn btn-primary btn-sm">
    Skip to main content
  </a>
  <AppNavbar />
  <main id="main-content" tabindex="-1">
    <RouterView />
  </main>
  <SearchModal />
  <CommandApprovalDialog />
  <div class="visually-hidden" aria-live="polite" aria-atomic="true">
    {{ compassStore.statusAnnouncement }}
  </div>
</template>
