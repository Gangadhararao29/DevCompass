<script setup lang="ts">
import {
  Compass,
  LayoutGrid,
  Moon,
  Pencil,
  Play,
  Search,
  Settings,
  ShieldAlert,
  ShieldCheck,
  Sun
} from '@lucide/vue';
import { RouterLink, useRoute } from 'vue-router';
import { useCompassStore } from '../stores/compassStore';
import { useRunsStore } from '../stores/runsStore';
import { useSystemStore } from '../stores/systemStore';

const route = useRoute();
const systemStore = useSystemStore();
const compassStore = useCompassStore();
const runsStore = useRunsStore();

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
      <div class="d-flex align-items-center gap-3 flex-wrap">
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
                <span
                  v-if="item.to === '/runs' && runsStore.activeRunCount > 0"
                  class="badge rounded-pill text-bg-success ms-1"
                >
                  {{ runsStore.activeRunCount }}
                </span>
              </RouterLink>
            </li>
          </ul>
        </nav>
      </div>

      <div class="d-flex align-items-center gap-2">
        <button
          type="button"
          class="btn btn-outline-secondary btn-sm d-inline-flex align-items-center gap-1"
          @click="compassStore.searchOpen = true"
        >
          <Search :size="15" aria-hidden="true" />
          <span>Search</span>
          <kbd class="ms-1 small">Ctrl+K</kbd>
        </button>

        <button
          type="button"
          class="btn btn-outline-secondary btn-sm d-inline-flex align-items-center gap-1"
          :aria-label="compassStore.state.theme === 'dark' ? 'Switch to light theme' : 'Switch to dark theme'"
          @click="compassStore.toggleTheme()"
        >
          <Sun v-if="compassStore.state.theme === 'dark'" :size="15" aria-hidden="true" />
          <Moon v-else :size="15" aria-hidden="true" />
          <span class="d-none d-sm-inline">{{ compassStore.state.theme === 'dark' ? 'Light' : 'Dark' }}</span>
        </button>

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
