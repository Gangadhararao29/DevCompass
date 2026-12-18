<script setup lang="ts">
import { nextTick, onMounted, ref, watch } from 'vue';
import { RefreshCw, Square } from '@lucide/vue';
import { useRunsStore } from '../stores/runsStore';

const runsStore = useRunsStore();
const autoScroll = ref(true);
const outputContainerRef = ref<HTMLPreElement | null>(null);

onMounted(() => {
  void runsStore.refreshRuns();
});

watch(
  () => runsStore.selectedLines.length,
  async () => {
    if (!autoScroll.value) return;
    await nextTick();
    if (outputContainerRef.value) {
      outputContainerRef.value.scrollTop = outputContainerRef.value.scrollHeight;
    }
  }
);

function badgeClass(status: string): string {
  switch (status) {
    case 'running':
      return 'text-bg-success';
    case 'failed':
      return 'text-bg-danger';
    default:
      return 'text-bg-secondary';
  }
}
</script>

<template>
  <section class="container-fluid px-3 py-4">
    <div class="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-3">
      <div>
        <h1 class="h3 mb-1">Runs</h1>
        <p class="text-body-secondary mb-0">
          Active and recent local process runs (last 5,000 lines kept per run; Job Objects terminate child trees on Stop/Quit).
        </p>
      </div>
      <button
        type="button"
        class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1"
        :disabled="runsStore.loading"
        @click="runsStore.refreshRuns()"
      >
        <RefreshCw :size="15" aria-hidden="true" />
        <span>Refresh</span>
      </button>
    </div>

    <div v-if="runsStore.error" class="alert alert-danger" role="alert">
      {{ runsStore.error }}
    </div>

    <div v-if="runsStore.runs.length === 0" class="card">
      <div class="card-body text-body-secondary">
        No runs started yet. Scan a repository in the Workspace and click <strong>Run</strong> on an ASP.NET Core project, package.json script, or saved command.
      </div>
    </div>

    <div v-else class="row g-3">
      <div class="col-lg-4">
        <div class="list-group">
          <button
            v-for="run in runsStore.runs"
            :key="run.id"
            type="button"
            class="list-group-item list-group-item-action text-start"
            :class="{ active: runsStore.selectedRun?.id === run.id }"
            @click="runsStore.selectedRunId = run.id"
          >
            <div class="d-flex justify-content-between align-items-start gap-2">
              <div>
                <div class="fw-semibold">{{ run.applicationName }} — {{ run.label }}</div>
                <div class="small opacity-75">{{ run.repositoryName }}</div>
              </div>
              <span class="badge" :class="badgeClass(run.status)">
                {{ run.status }}<template v-if="run.exitCode !== null"> ({{ run.exitCode }})</template>
              </span>
            </div>
          </button>
        </div>
      </div>

      <div v-if="runsStore.selectedRun" class="col-lg-8">
        <div class="card">
          <div class="card-header d-flex flex-wrap justify-content-between align-items-center gap-2">
            <div>
              <h2 class="h6 mb-0">
                {{ runsStore.selectedRun.applicationName }} — {{ runsStore.selectedRun.label }}
              </h2>
              <div class="small text-body-secondary text-break">
                <code>{{ runsStore.selectedRun.executable }} {{ runsStore.selectedRun.arguments.join(' ') }}</code>
                • <code>{{ runsStore.selectedRun.workingDirectory }}</code>
              </div>
            </div>
            <div class="d-flex align-items-center gap-2">
              <div class="form-check form-check-inline mb-0 small">
                <input id="auto-scroll-check" v-model="autoScroll" type="checkbox" class="form-check-input" />
                <label for="auto-scroll-check" class="form-check-label">Auto-scroll</label>
              </div>
              <button
                v-if="runsStore.selectedRun.status === 'running'"
                type="button"
                class="btn btn-danger btn-sm d-inline-flex align-items-center gap-1"
                @click="runsStore.stopRun(runsStore.selectedRun.id)"
              >
                <Square :size="14" aria-hidden="true" />
                <span>Stop</span>
              </button>
            </div>
          </div>

          <div class="card-body p-0">
            <pre
              ref="outputContainerRef"
              class="m-0 p-3 bg-dark text-light font-monospace small overflow-auto"
              style="block-size: 60dvh"
            ><template v-if="runsStore.selectedLines.length === 0">(Waiting for output...)</template><div
              v-for="line in runsStore.selectedLines"
              :key="line.sequence"
              :class="{
                'text-danger': line.stream === 'stderr',
                'text-info': line.stream === 'system'
              }"
            >{{ line.text }}</div></pre>
          </div>

          <div class="card-footer small text-body-secondary d-flex justify-content-between">
            <span>Lines buffered: {{ runsStore.selectedLines.length }} / 5000</span>
            <span>Started: {{ new Date(runsStore.selectedRun.startedAtUtc).toLocaleTimeString() }}</span>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
