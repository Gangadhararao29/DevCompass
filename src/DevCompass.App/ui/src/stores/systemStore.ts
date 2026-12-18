import { defineStore } from 'pinia';
import { ref } from 'vue';
import { ApiError, fetchSystemHealth, probeUnauthenticatedHealth } from '../api/client';
import { hasSessionToken } from '../api/sessionToken';
import type { SystemHealth } from '../types/system';

export const useSystemStore = defineStore('system', () => {
  const health = ref<SystemHealth | null>(null);
  const loading = ref(false);
  const error = ref<string | null>(null);
  const tokenPresent = ref(hasSessionToken());
  const unauthenticatedProbe = ref<{ status: number; detail: string } | null>(null);

  async function loadHealth(): Promise<void> {
    tokenPresent.value = hasSessionToken();
    loading.value = true;
    error.value = null;

    try {
      health.value = await fetchSystemHealth();
    } catch (err) {
      if (err instanceof ApiError) {
        error.value = `${err.title}: ${err.message}`;
      } else if (err instanceof Error) {
        error.value = err.message;
      } else {
        error.value = 'Could not reach the DevCompass local API.';
      }
    } finally {
      loading.value = false;
    }
  }

  async function testUnauthenticatedRejection(): Promise<void> {
    unauthenticatedProbe.value = await probeUnauthenticatedHealth();
  }

  return {
    health,
    loading,
    error,
    tokenPresent,
    unauthenticatedProbe,
    loadHealth,
    testUnauthenticatedRejection
  };
});
