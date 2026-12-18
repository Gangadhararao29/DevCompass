<script setup lang="ts">
import { Compass, LayoutGrid, Pencil, Play, Settings, ShieldCheck, ShieldAlert } from 'lucide-vue-next';
import { RouterLink, useRoute } from 'vue-router';
import { useSystemStore } from '../stores/systemStore';

const route = useRoute();
const systemStore = useSystemStore();

const navItems = [
  { to: '/', label: 'Workspace', icon: LayoutGrid },
  { to: '/editor', label: 'Editor', icon: Pencil },
  { to: '/runs', label: 'Runs', icon: Play },
  { to: '/settings', label: 'Settings', icon: Settings }
] as const;
</script>

<template>
  <header class="border-bottom bg-body">
    <div class="container-fluid px-3 py-2 d-flex flex-wrap align-items-center justify-content-between gap-3">
      <div class="d-flex align-items-center gap-3">
        <RouterLink to="/" class="d-inline-flex align-items-center gap-2 text-decoration-none text-body fw-semibold">
          <Compass :size="22" aria-hidden="true" class="text-primary" />
          <span>DevCompass</span>
        </RouterLink>

        <nav aria-label="Primary">
          <ul class="nav nav-pills gap-1 mb-0">
            <li v-for="item in navItems" :key="item.to" class="nav-item">
              <RouterLink
                :to="item.to"
                class="nav-link d-inline-flex align-items-center gap-1 py-1 px-2"
                :aria-current="route.path === item.to ? 'page' : undefined"
              >
                <component :is="item.icon" :size="16" aria-hidden="true" />
                <span>{{ item.label }}</span>
              </RouterLink>
            </li>
          </ul>
        </nav>
      </div>

      <div class="d-flex align-items-center gap-2">
        <span
          v-if="systemStore.tokenPresent"
          class="badge text-bg-success d-inline-flex align-items-center gap-1"
        >
          <ShieldCheck :size="14" aria-hidden="true" />
          <span>Session Active</span>
        </span>
        <span
          v-else
          class="badge text-bg-warning d-inline-flex align-items-center gap-1"
        >
          <ShieldAlert :size="14" aria-hidden="true" />
          <span>No Session Token</span>
        </span>
      </div>
    </div>
  </header>
</template>
