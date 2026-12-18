<script setup lang="ts">
import { computed, ref } from 'vue';
import { RouterLink } from 'vue-router';
import {
  AlertTriangle,
  Check,
  Copy,
  Database,
  ExternalLink,
  Folder,
  FolderGit2,
  GitBranch,
  Globe,
  HardDrive,
  Pencil,
  Plus,
  RefreshCw,
  Server,
  Sparkles,
  Star
} from '@lucide/vue';
import { useCompassStore } from '../stores/compassStore';
import { buildGitHubLinks, isSafeHttpUrl, type ResourceRecord } from '../types/config';

const store = useCompassStore();
const sidebarFilter = ref('');
const copiedKey = ref<string | null>(null);

const filteredApplications = computed(() => {
  const q = sidebarFilter.value.trim().toLowerCase();
  if (!q) return store.applications;
  return store.applications.filter((app) => {
    const text = `${app.name} ${app.description} ${app.tags.join(' ')}`.toLowerCase();
    return text.includes(q);
  });
});

interface ResourceGroup {
  key: string;
  title: string;
  resources: ResourceRecord[];
}

const groupedResources = computed<ResourceGroup[]>(() => {
  const env = store.selectedEnvironment;
  if (!env) return [];

  const buckets: Record<string, ResourceRecord[]> = {
    url: [],
    sql: [],
    server: [],
    folder: [],
    cloud: [],
    other: []
  };

  for (const res of env.resources) {
    const kind = res.kind.toLowerCase();
    if (kind in buckets) {
      buckets[kind].push(res);
    } else {
      buckets.other.push(res);
    }
  }

  const orderedMeta: Array<{ key: string; title: string }> = [
    { key: 'url', title: 'Web & URLs' },
    { key: 'sql', title: 'SQL Databases' },
    { key: 'server', title: 'Servers & IIS' },
    { key: 'folder', title: 'Folders' },
    { key: 'cloud', title: 'Cloud' },
    { key: 'other', title: 'Others' }
  ];

  return orderedMeta
    .map((m) => ({ key: m.key, title: m.title, resources: buckets[m.key] }))
    .filter((g) => g.resources.length > 0);
});

async function copyValue(key: string, value: string): Promise<void> {
  if (!value) return;
  try {
    await navigator.clipboard.writeText(value);
    copiedKey.value = key;
    store.announce('Copied value to clipboard.');
    window.setTimeout(() => {
      if (copiedKey.value === key) copiedKey.value = null;
    }, 1500);
  } catch {
    store.announce('Clipboard copy failed.');
  }
}

function formatRepoType(type: string): string {
  switch (type.toLowerCase()) {
    case 'backend':
    case 'api':
      return 'Backend';
    case 'frontend':
    case 'ui':
      return 'Frontend';
    case 'sql':
      return 'SQL';
    default:
      return type || 'Other';
  }
}
</script>

<template>
  <div class="container-fluid px-3 py-3">
    <div v-if="store.isCorrupt" class="alert alert-danger d-flex flex-wrap align-items-center justify-content-between gap-2" role="alert">
      <div>
        <strong>Corrupt config.json detected:</strong> {{ store.corruptError }}
        <span class="d-block small">Your original file has been preserved untouched.</span>
      </div>
      <div class="d-flex gap-2">
        <button
          v-if="store.backups.length > 0"
          type="button"
          class="btn btn-light btn-sm"
          :disabled="store.saving"
          @click="store.recoverLatestBackup()"
        >
          Restore Latest Backup ({{ store.backups[0].fileName }})
        </button>
        <RouterLink to="/settings" class="btn btn-outline-light btn-sm">
          Manage Backups
        </RouterLink>
      </div>
    </div>

    <div v-if="store.error" class="alert alert-danger d-flex align-items-center justify-content-between gap-2" role="alert">
      <span>{{ store.error }}</span>
      <button type="button" class="btn btn-outline-light btn-sm" @click="store.loadAll()">
        <RefreshCw :size="14" aria-hidden="true" /> Retry
      </button>
    </div>

    <div v-if="store.loading" class="alert alert-info" role="status">
      Loading applications and settings...
    </div>

    <div v-else-if="!store.isCorrupt && store.applications.length === 0" class="card mx-auto my-4" style="max-inline-size: 40rem">
      <div class="card-body p-4 text-center">
        <h1 class="h4 mb-2">Welcome to DevCompass</h1>
        <p class="text-body-secondary mb-4">
          No applications are configured yet. Create your first application, load a synthetic sample application, or import an existing configuration in Settings.
        </p>
        <div class="d-flex flex-wrap justify-content-center gap-2">
          <RouterLink to="/editor?new=1" class="btn btn-primary d-inline-flex align-items-center gap-1">
            <Plus :size="16" aria-hidden="true" />
            <span>Create Application</span>
          </RouterLink>
          <button
            type="button"
            class="btn btn-outline-primary d-inline-flex align-items-center gap-1"
            :disabled="store.saving"
            @click="store.loadSampleApplication()"
          >
            <Sparkles :size="16" aria-hidden="true" />
            <span>Load Sample Application</span>
          </button>
          <RouterLink to="/settings" class="btn btn-outline-secondary">
            Import JSON
          </RouterLink>
        </div>
      </div>
    </div>

    <div v-else-if="store.applications.length > 0" class="d-flex flex-column flex-lg-row gap-3">
      <aside class="workspace-sidebar">
        <div class="card">
          <div class="card-body p-3">
            <search>
              <label for="sidebar-app-search" class="visually-hidden">Filter applications</label>
              <input
                id="sidebar-app-search"
                v-model="sidebarFilter"
                type="search"
                class="form-control form-control-sm mb-3"
                placeholder="Filter applications..."
                autocorrect="off"
                autocapitalize="none"
                spellcheck="false"
              />
            </search>

            <div v-if="store.favouriteApps.length > 0 && !sidebarFilter" class="mb-3">
              <h2 class="h6 text-uppercase text-body-secondary small mb-2">Favourites</h2>
              <ul class="list-group list-group-flush">
                <li v-for="app in store.favouriteApps" :key="`fav-${app.id}`" class="list-group-item px-0 py-1 border-0">
                  <button
                    type="button"
                    class="btn btn-sm w-100 text-start"
                    :class="app.id === store.selectedAppId ? 'btn-primary' : 'btn-outline-secondary'"
                    @click="store.selectApplication(app.id)"
                  >
                    {{ app.name }}
                  </button>
                </li>
              </ul>
            </div>

            <div v-if="store.recentApps.length > 0 && !sidebarFilter" class="mb-3">
              <h2 class="h6 text-uppercase text-body-secondary small mb-2">Recent</h2>
              <ul class="list-group list-group-flush">
                <li v-for="app in store.recentApps.slice(0, 5)" :key="`rec-${app.id}`" class="list-group-item px-0 py-1 border-0">
                  <button
                    type="button"
                    class="btn btn-sm btn-link text-start text-decoration-none w-100 px-1 py-0"
                    @click="store.selectApplication(app.id)"
                  >
                    {{ app.name }}
                  </button>
                </li>
              </ul>
            </div>

            <div class="d-flex align-items-center justify-content-between mb-2">
              <h2 class="h6 text-uppercase text-body-secondary small mb-0">Applications</h2>
              <RouterLink to="/editor?new=1" class="btn btn-outline-primary btn-sm py-0 px-2">
                + New
              </RouterLink>
            </div>

            <p v-if="filteredApplications.length === 0" class="small text-body-secondary mb-0">
              No applications match "{{ sidebarFilter }}".
            </p>

            <ul v-else class="list-group">
              <li
                v-for="app in filteredApplications"
                :key="app.id"
                class="list-group-item p-1 d-flex align-items-center gap-1"
                :class="{ active: app.id === store.selectedAppId }"
              >
                <button
                  type="button"
                  class="btn btn-sm text-start flex-grow-1 border-0"
                  :class="app.id === store.selectedAppId ? 'text-white fw-semibold' : 'text-body'"
                  @click="store.selectApplication(app.id)"
                >
                  {{ app.name }}
                </button>
                <button
                  type="button"
                  class="btn btn-sm border-0 p-1"
                  :class="app.id === store.selectedAppId ? 'text-white' : 'text-warning'"
                  :aria-label="`${store.isFavourite(app.id) ? 'Unfavourite' : 'Favourite'} ${app.name}`"
                  :aria-pressed="store.isFavourite(app.id)"
                  @click="store.toggleFavourite(app.id)"
                >
                  <Star :size="15" :fill="store.isFavourite(app.id) ? 'currentColor' : 'none'" aria-hidden="true" />
                </button>
              </li>
            </ul>
          </div>
        </div>
      </aside>

      <section v-if="store.selectedApp" class="flex-grow-1 min-w-0">
        <div class="card mb-3">
          <div class="card-body">
            <div class="d-flex flex-wrap align-items-start justify-content-between gap-2">
              <div>
                <div class="d-flex align-items-center gap-2 flex-wrap">
                  <h1 class="h3 mb-0">{{ store.selectedApp.name }}</h1>
                  <span v-for="tag in store.selectedApp.tags" :key="tag" class="badge text-bg-secondary">
                    {{ tag }}
                  </span>
                </div>
                <p v-if="store.selectedApp.description" class="text-body-secondary mt-1 mb-0">
                  {{ store.selectedApp.description }}
                </p>
              </div>
              <div class="d-flex gap-2">
                <button
                  type="button"
                  class="btn btn-outline-warning btn-sm d-inline-flex align-items-center gap-1"
                  :aria-pressed="store.isFavourite(store.selectedApp.id)"
                  @click="store.toggleFavourite(store.selectedApp.id)"
                >
                  <Star :size="15" :fill="store.isFavourite(store.selectedApp.id) ? 'currentColor' : 'none'" aria-hidden="true" />
                  <span>{{ store.isFavourite(store.selectedApp.id) ? 'Favourited' : 'Favourite' }}</span>
                </button>
                <RouterLink
                  :to="`/editor?appId=${encodeURIComponent(store.selectedApp.id)}`"
                  class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1"
                >
                  <Pencil :size="15" aria-hidden="true" />
                  <span>Edit</span>
                </RouterLink>
              </div>
            </div>

            <p v-if="store.selectedApp.notes" class="mt-3 mb-0 small bg-body-tertiary p-2 rounded border">
              {{ store.selectedApp.notes }}
            </p>
          </div>
        </div>

        <div class="mb-3">
          <div v-if="store.sortedEnvironments.length === 0" class="card">
            <div class="card-body text-body-secondary">
              No environments configured for this application.
              <RouterLink :to="`/editor?appId=${encodeURIComponent(store.selectedApp.id)}`">Add one in the Editor</RouterLink>.
            </div>
          </div>

          <template v-else>
            <div role="tablist" aria-label="Environments" class="d-flex gap-2 border-bottom pb-1 mb-3 overflow-x-auto">
              <button
                v-for="env in store.sortedEnvironments"
                :key="env.id"
                type="button"
                role="tab"
                class="btn btn-sm env-tab flex-shrink-0"
                :class="[
                  env.isProduction ? 'env-tab-prod text-danger' : 'text-body',
                  store.selectedEnvironment?.id === env.id ? 'bg-body border' : 'btn-link text-decoration-none'
                ]"
                :aria-selected="store.selectedEnvironment?.id === env.id"
                @click="store.selectEnvironment(store.selectedApp.id, env.id)"
              >
                {{ env.name }}
                <span v-if="env.isProduction" class="badge text-bg-danger ms-1">PROD</span>
              </button>
            </div>

            <div v-if="store.selectedEnvironment">
              <div
                v-if="store.selectedEnvironment.isProduction"
                class="production-banner mb-3 d-flex align-items-center gap-2"
                role="status"
              >
                <AlertTriangle :size="18" aria-hidden="true" />
                <span>PRODUCTION ENVIRONMENT — Verify before opening tools or making changes.</span>
              </div>

              <div v-if="groupedResources.length === 0" class="card mb-3">
                <div class="card-body text-body-secondary">
                  No resources configured for {{ store.selectedEnvironment.name }}.
                </div>
              </div>

              <div v-for="group in groupedResources" :key="group.key" class="mb-4">
                <h2 class="h5 mb-2 d-flex align-items-center gap-2">
                  <Globe v-if="group.key === 'url'" :size="18" aria-hidden="true" />
                  <Database v-else-if="group.key === 'sql'" :size="18" aria-hidden="true" />
                  <Server v-else-if="group.key === 'server' || group.key === 'cloud'" :size="18" aria-hidden="true" />
                  <Folder v-else-if="group.key === 'folder'" :size="18" aria-hidden="true" />
                  <HardDrive v-else :size="18" aria-hidden="true" />
                  <span>{{ group.title }}</span>
                </h2>

                <div class="row g-3">
                  <div v-for="res in group.resources" :key="res.id" class="col-md-6">
                    <div class="card h-100">
                      <div class="card-body">
                        <div class="d-flex justify-content-between align-items-start gap-2 mb-2">
                          <h3 class="h6 mb-0">{{ res.label }}</h3>
                          <span class="badge text-bg-light border text-uppercase">{{ res.kind }}</span>
                        </div>

                        <dl class="row small mb-0">
                          <template v-for="(val, fieldKey) in res.fields" :key="fieldKey">
                            <template v-if="val">
                              <dt class="col-sm-4 text-body-secondary">{{ fieldKey }}</dt>
                              <dd class="col-sm-8 d-flex align-items-center justify-content-between gap-2 mb-1 text-break">
                                <a
                                  v-if="(fieldKey === 'url' || fieldKey === 'portalUrl') && isSafeHttpUrl(val)"
                                  :href="val"
                                  target="_blank"
                                  rel="noopener noreferrer"
                                  class="d-inline-flex align-items-center gap-1 text-break"
                                >
                                  <span>{{ val }}</span>
                                  <ExternalLink :size="13" aria-hidden="true" class="flex-shrink-0" />
                                </a>
                                <span v-else>{{ val }}</span>

                                <button
                                  type="button"
                                  class="btn btn-outline-secondary btn-sm py-0 px-1 flex-shrink-0"
                                  :aria-label="`Copy ${fieldKey} for ${res.label}`"
                                  @click="copyValue(`${res.id}:${fieldKey}`, val)"
                                >
                                  <Check v-if="copiedKey === `${res.id}:${fieldKey}`" :size="13" aria-hidden="true" />
                                  <Copy v-else :size="13" aria-hidden="true" />
                                </button>
                              </dd>
                            </template>
                          </template>
                        </dl>

                        <p v-if="res.notes" class="small text-body-secondary mt-2 mb-0 border-top pt-2">
                          {{ res.notes }}
                        </p>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            </div>
          </template>
        </div>

        <div class="card">
          <div class="card-body">
            <h2 class="h5 mb-3 d-flex align-items-center gap-2">
              <FolderGit2 :size="18" aria-hidden="true" />
              <span>Repositories</span>
            </h2>

            <p v-if="store.selectedApp.repositories.length === 0" class="text-body-secondary mb-0">
              No repositories configured yet.
            </p>

            <div v-else class="row g-3">
              <div v-for="repo in store.selectedApp.repositories" :key="repo.id" class="col-md-6">
                <div class="border rounded p-3 h-100 bg-body-tertiary">
                  <div class="d-flex justify-content-between align-items-start gap-2 mb-2">
                    <div>
                      <h3 class="h6 mb-0">{{ repo.name }}</h3>
                      <span class="small text-body-secondary d-inline-flex align-items-center gap-1">
                        <GitBranch :size="13" aria-hidden="true" />
                        <span>{{ repo.defaultBranch || 'main' }} • IDE: {{ repo.ide }}</span>
                      </span>
                    </div>
                    <span class="badge text-bg-primary">{{ formatRepoType(repo.type) }}</span>
                  </div>

                  <div class="small mb-2">
                    <div class="text-body-secondary">Local Path:</div>
                    <div class="d-flex align-items-center justify-content-between gap-2">
                      <code class="text-break">
                        {{ store.effectiveRepoPath(repo).path || '(not set)' }}
                      </code>
                      <button
                        v-if="store.effectiveRepoPath(repo).path"
                        type="button"
                        class="btn btn-outline-secondary btn-sm py-0 px-1 flex-shrink-0"
                        :aria-label="`Copy path for ${repo.name}`"
                        @click="copyValue(`repo:${repo.id}`, store.effectiveRepoPath(repo).path)"
                      >
                        <Check v-if="copiedKey === `repo:${repo.id}`" :size="13" aria-hidden="true" />
                        <Copy v-else :size="13" aria-hidden="true" />
                      </button>
                    </div>
                    <span v-if="store.effectiveRepoPath(repo).isOverride" class="badge text-bg-info mt-1">
                      Personal override active
                    </span>
                  </div>

                  <div v-if="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)" class="d-flex flex-wrap gap-2 mt-2">
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.repo"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-outline-secondary btn-sm py-0 px-2"
                    >
                      Repo
                    </a>
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.pullRequests"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-outline-secondary btn-sm py-0 px-2"
                    >
                      PRs
                    </a>
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.branch"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-outline-secondary btn-sm py-0 px-2"
                    >
                      Branch
                    </a>
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.actions"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-outline-secondary btn-sm py-0 px-2"
                    >
                      Actions
                    </a>
                  </div>
                </div>
              </div>
            </div>
          </div>
        </div>
      </section>
    </div>
  </div>
</template>
