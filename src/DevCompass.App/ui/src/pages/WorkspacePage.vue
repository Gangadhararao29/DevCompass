<script setup lang="ts">
import { onMounted } from 'vue';
import { RefreshCw, ShieldCheck } from 'lucide-vue-next';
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
    <div class="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-4">
      <div>
        <h1 class="h3 mb-1">Workspace</h1>
        <p class="text-body-secondary mb-0">
          M1 Shell active. Applications, environments, and resources will load here in M2.
        </p>
      </div>
      <button
        type="button"
        class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1"
        :disabled="systemStore.loading"
        @click="systemStore.loadHealth()"
      >
        <RefreshCw :size="15" aria-hidden="true" />
        <span>Refresh Status</span>
      </button>
    </div>

    <div v-if="systemStore.loading" class="alert alert-info" role="status">
      Checking local DevCompass API connection...
    </div>

    <div v-else-if="systemStore.error" class="alert alert-danger" role="alert">
      <strong>API request blocked or failed:</strong> {{ systemStore.error }}
    </div>

    <div v-else-if="systemStore.health" class="row g-3">
      <div class="col-md-6">
        <div class="card h-100">
          <div class="card-body">
            <h2 class="h5 card-title">Host Connection</h2>
            <dl class="row mb-0 mt-3">
              <dt class="col-sm-4 text-body-secondary">Version</dt>
              <dd class="col-sm-8">{{ systemStore.health.version }} ({{ systemStore.health.milestone }})</dd>
              <dt class="col-sm-4 text-body-secondary">Loopback Port</dt>
              <dd class="col-sm-8"><code>127.0.0.1:{{ systemStore.health.port ?? 'N/A' }}</code></dd>
              <dt class="col-sm-4 text-body-secondary">Data Directory</dt>
              <dd class="col-sm-8 text-break"><code>{{ systemStore.health.dataDirectory }}</code></dd>
            </dl>
          </div>
        </div>
      </div>

      <div class="col-md-6">
        <div class="card h-100">
          <div class="card-body">
            <h2 class="h5 card-title">Token Protection Check</h2>
            <p class="card-text text-body-secondary mt-2">
              Every <code>/api</code> call requires the per-launch <code>X-DevCompass-Token</code> header.
            </p>
            <button
              type="button"
              class="btn btn-outline-secondary btn-sm d-inline-flex align-items-center gap-1"
              @click="systemStore.testUnauthenticatedRejection()"
            >
              <ShieldCheck :size="15" aria-hidden="true" />
              <span>Test Request Without Token</span>
            </button>
            <p
              v-if="systemStore.unauthenticatedProbe"
              class="mt-3 mb-0 small"
              :class="systemStore.unauthenticatedProbe.status === 401 ? 'text-success' : 'text-danger'"
              role="status"
            >
              Result: HTTP {{ systemStore.unauthenticatedProbe.status }} — {{ systemStore.unauthenticatedProbe.detail }}
            </p>
          </div>
        </div>
      </div>
    </div>

    <div v-else class="card">
      <div class="card-body text-body-secondary">
        No host status loaded yet. Click <strong>Refresh Status</strong> to query the local server.
      </div>
    </div>
  </section>
</template>
