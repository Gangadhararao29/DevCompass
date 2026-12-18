<script setup lang="ts">
import { computed, ref } from 'vue';
import { RouterLink, useRouter } from 'vue-router';
import {
  AlertTriangle,
  Check,
  Code2,
  Copy,
  Database,
  ExternalLink,
  Folder,
  FolderGit2,
  FolderOpen,
  FolderSearch,
  GitBranch,
  Globe,
  HardDrive,
  Monitor,
  Pencil,
  Play,
  Plus,
  RefreshCw,
  Server,
  Sparkles,
  Star,
  Terminal
} from '@lucide/vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import * as actionsApi from '../api/actionsApi';
import * as configApi from '../api/configApi';
import { formatError, useCompassStore } from '../stores/compassStore';
import { useRunsStore } from '../stores/runsStore';
import type { LaunchActionRequest, ProjectDiscoveryResult, RepositoryScanResult } from '../types/actions';
import { buildGitHubLinks, isSafeHttpUrl, resolvePathUnderRoot, type ResourceRecord } from '../types/config';

const store = useCompassStore();
const runsStore = useRunsStore();
const router = useRouter();

const sidebarFilter = ref('');
const copiedKey = ref<string | null>(null);
const actionMessage = ref<{ type: 'success' | 'info' | 'danger'; text: string; details?: string | null } | null>(null);

// Root folder quick-setup on first launch
const masterFolderPath = ref('');
const masterAppName = ref('');
const masterScanning = ref(false);
const includeDiscoveredFolders = ref(true);
const firstLaunchPreview = ref<ProjectDiscoveryResult | null>(null);

// Rediscover banner for existing project
const rediscoverResult = ref<ProjectDiscoveryResult | null>(null);
const rediscovering = ref(false);

// Per-repo project scan results
const scanResults = ref<Record<string, RepositoryScanResult>>({});
const scanningRepoIds = ref<Record<string, boolean>>({});

// Production confirmation dialog state
const prodConfirm = ref<{
  open: boolean;
  action: string;
  payload: LaunchActionRequest;
  message: string;
} | null>(null);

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

async function runAction(action: string, payload: LaunchActionRequest): Promise<void> {
  actionMessage.value = null;
  try {
    const response = await actionsApi.executeAction(action, payload);
    if (response.requiresProductionConfirmation) {
      prodConfirm.value = {
        open: true,
        action,
        payload,
        message: response.message ?? 'Confirm running this action against PRODUCTION.'
      };
      return;
    }

    if (response.result) {
      let copiedHost = false;
      if (response.result.serverNameToCopy) {
        try {
          await navigator.clipboard.writeText(response.result.serverNameToCopy);
          copiedHost = true;
        } catch {
          // Clipboard permission optional.
        }
      }
      const alertType = response.result.requiresManualCompletion ? 'info' : 'success';
      const copyNote = response.result.serverNameToCopy
        ? copiedHost
          ? ` Copied '${response.result.serverNameToCopy}' to clipboard.`
          : ` Copy '${response.result.serverNameToCopy}' manually if needed.`
        : '';
      actionMessage.value = {
        type: alertType,
        text: `${response.result.message}${copyNote}`,
        details: response.result.nextSteps ?? null
      };
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Launch action failed.') };
  }
}

async function confirmProductionAction(): Promise<void> {
  const pending = prodConfirm.value;
  prodConfirm.value = null;
  if (!pending) return;
  await runAction(pending.action, { ...pending.payload, confirmProduction: true });
}

async function scanRepo(repoId: string): Promise<void> {
  actionMessage.value = null;
  scanningRepoIds.value[repoId] = true;
  try {
    scanResults.value[repoId] = await actionsApi.scanRepository(repoId);
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Repository scan failed.') };
  } finally {
    scanningRepoIds.value[repoId] = false;
  }
}

async function startProjectOrCommand(payload: {
  repositoryId: string;
  commandId?: string;
  projectPath?: string;
  scriptName?: string;
}): Promise<void> {
  if (!store.selectedApp) return;
  actionMessage.value = null;
  try {
    const started = await runsStore.startRun({
      applicationId: store.selectedApp.id,
      repositoryId: payload.repositoryId,
      commandId: payload.commandId,
      projectPath: payload.projectPath,
      scriptName: payload.scriptName
    });
    if (started) {
      await router.push('/runs');
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Could not start command.') };
  }
}

async function browseMasterFolder(): Promise<void> {
  try {
    const picked = await configApi.pickFolder(masterFolderPath.value || undefined);
    if (!picked.cancelled && picked.path) {
      masterFolderPath.value = picked.path;
      firstLaunchPreview.value = null;
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Could not open folder picker.') };
  }
}

async function previewProjectDiscovery(): Promise<void> {
  if (!masterFolderPath.value.trim()) return;
  actionMessage.value = null;
  masterScanning.value = true;
  try {
    const res = await actionsApi.discoverProjectRoot(
      masterFolderPath.value.trim(),
      masterAppName.value.trim() || undefined,
      false,
      includeDiscoveredFolders.value
    );
    firstLaunchPreview.value = res.discovery;
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Project root scan failed.') };
  } finally {
    masterScanning.value = false;
  }
}

async function scanAndCreateFromMaster(): Promise<void> {
  if (!masterFolderPath.value.trim()) return;
  actionMessage.value = null;
  masterScanning.value = true;
  try {
    const res = await actionsApi.discoverProjectRoot(
      masterFolderPath.value.trim(),
      masterAppName.value.trim() || undefined,
      true,
      includeDiscoveredFolders.value,
      store.config.revision
    );
    if (res.createdConfig) {
      firstLaunchPreview.value = null;
      await store.loadAll();
      if (res.application) {
        await store.selectApplication(res.application.id);
      }
      actionMessage.value = {
        type: 'success',
        text: `Created project '${res.application?.name ?? res.discovery.suggestedProjectName}' with ${res.discovery.repositories.length} repository/repositories.`
      };
    }
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Project root discovery failed.') };
  } finally {
    masterScanning.value = false;
  }
}

async function rediscoverSelectedProject(): Promise<void> {
  if (!store.selectedApp?.rootPath) return;
  actionMessage.value = null;
  rediscovering.value = true;
  try {
    rediscoverResult.value = await actionsApi.rediscoverProject(store.selectedApp.id);
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Rediscovery failed.') };
  } finally {
    rediscovering.value = false;
  }
}

const newlyDiscoveredRepos = computed(() => {
  if (!rediscoverResult.value || !store.selectedApp) return [];
  const root = store.selectedApp.rootPath;
  const existing = new Set(
    store.selectedApp.repositories.map((r) => resolvePathUnderRoot(root, r.localPath).toLowerCase())
  );
  return rediscoverResult.value.repositories.filter(
    (d) => !existing.has(d.localPath.replace(/[\\/]+$/, '').toLowerCase())
  );
});

const newlyDiscoveredFolders = computed(() => {
  if (!rediscoverResult.value || !store.selectedApp) return [];
  const root = store.selectedApp.rootPath;
  const existing = new Set(
    (store.selectedApp.folders ?? []).map((f) => resolvePathUnderRoot(root, f.localPath).toLowerCase())
  );
  return rediscoverResult.value.folders.filter(
    (d) => !existing.has(d.localPath.replace(/[\\/]+$/, '').toLowerCase())
  );
});

async function applyRediscovery(): Promise<void> {
  if (!store.selectedApp || !rediscoverResult.value) return;
  const updatedApp = JSON.parse(JSON.stringify(store.selectedApp)) as typeof store.selectedApp;
  updatedApp.folders = updatedApp.folders ?? [];

  for (const r of newlyDiscoveredRepos.value) {
    updatedApp.repositories.push({
      id: crypto.randomUUID(),
      name: r.name,
      type: r.suggestedType,
      gitHubUrl: r.gitHubUrl,
      defaultBranch: r.defaultBranch,
      localPath: r.localPath,
      ide: r.suggestedIde,
      commands: []
    });
  }

  for (const f of newlyDiscoveredFolders.value) {
    updatedApp.folders.push({
      id: crypto.randomUUID(),
      name: f.name,
      localPath: f.localPath,
      kind: f.kind,
      notes: ''
    });
  }

  try {
    await store.saveApplication(updatedApp, false);
    rediscoverResult.value = null;
    actionMessage.value = { type: 'success', text: 'Updated project with newly discovered repositories and folders.' };
  } catch (err) {
    actionMessage.value = { type: 'danger', text: formatError(err, 'Failed to save rediscovered items.') };
  }
}

function formatRepoType(type: string): string {
  switch (type.toLowerCase()) {
    case 'ui':
      return 'UI';
    case 'api':
      return 'API';
    case 'database':
      return 'Database';
    case 'worker':
      return 'Worker';
    case 'shared-library':
    case 'shared':
      return 'Shared Library';
    case 'backend':
      return 'Backend';
    case 'frontend':
      return 'Frontend';
    case 'sql':
      return 'SQL';
    case 'other':
      return 'Other';
    default:
      return type || '';
  }
}

function formatIdeName(ide: string): string {
  switch (ide) {
    case 'visualStudio':
      return 'Visual Studio';
    case 'vsCode':
      return 'VS Code';
    case 'ssms':
      return 'SSMS';
    case 'none':
      return 'None';
    default:
      return ide;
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

    <div v-if="actionMessage" class="alert d-flex justify-content-between align-items-start gap-2" :class="`alert-${actionMessage.type}`" role="status">
      <div>
        <div>{{ actionMessage.text }}</div>
        <div v-if="actionMessage.details" class="small mt-1">{{ actionMessage.details }}</div>
      </div>
      <button type="button" class="btn-close" aria-label="Dismiss message" @click="actionMessage = null" />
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

    <div v-else-if="!store.isCorrupt && store.applications.length === 0" class="card mx-auto my-4" style="max-inline-size: 50rem">
      <div class="card-body p-4">
        <h1 class="h4 mb-2 text-center">Welcome to DevCompass</h1>
        <p class="text-body-secondary mb-4 text-center">
          Select one project root folder to discover repositories (single-repo or multi-repo) and project folders strictly inside that root, or create a project manually.
        </p>

        <div class="border rounded p-3 mb-4 bg-body-tertiary">
          <h2 class="h6 mb-2 d-flex align-items-center gap-2">
            <FolderSearch :size="16" aria-hidden="true" />
            <span>Create Project from Root Folder</span>
          </h2>
          <div class="row g-2 align-items-end">
            <div class="col-md-6">
              <label for="master-folder-input" class="form-label small mb-1">Project Root Folder</label>
              <div class="input-group input-group-sm">
                <input
                  id="master-folder-input"
                  v-model="masterFolderPath"
                  type="text"
                  class="form-control"
                  placeholder="e.g. D:\Code\CompanyProject"
                  @input="firstLaunchPreview = null"
                />
                <button type="button" class="btn btn-outline-secondary" @click="browseMasterFolder()">Browse</button>
              </div>
            </div>
            <div class="col-md-3">
              <label for="master-app-name" class="form-label small mb-1">Project Name (optional)</label>
              <input id="master-app-name" v-model="masterAppName" type="text" class="form-control form-control-sm" placeholder="Folder name" />
            </div>
            <div class="col-md-3 d-flex gap-1">
              <button
                type="button"
                class="btn btn-outline-primary btn-sm flex-grow-1"
                :disabled="masterScanning || !masterFolderPath.trim()"
                @click="previewProjectDiscovery()"
              >
                Preview
              </button>
              <button
                type="button"
                class="btn btn-primary btn-sm flex-grow-1"
                :disabled="masterScanning || !masterFolderPath.trim()"
                @click="scanAndCreateFromMaster()"
              >
                {{ masterScanning ? 'Scanning...' : 'Scan & Add' }}
              </button>
            </div>
          </div>

          <div class="form-check mt-2">
            <input id="include-folders-check" v-model="includeDiscoveredFolders" type="checkbox" class="form-check-input" />
            <label for="include-folders-check" class="form-check-label small">
              Include non-repository folders (e.g. Documentation) as project resources
            </label>
          </div>

          <div v-if="firstLaunchPreview" class="mt-3 pt-3 border-top small">
            <div class="fw-semibold mb-2">
              Project: {{ masterAppName.trim() || firstLaunchPreview.suggestedProjectName }}
              <span class="text-body-secondary fw-normal">({{ firstLaunchPreview.rootPath }})</span>
            </div>
            <div v-if="firstLaunchPreview.repositories.length === 0" class="text-body-secondary mb-2">
              No repositories detected under this folder. You can still create the project and add repositories manually.
            </div>
            <ul v-else class="list-group list-group-flush mb-2">
              <li v-for="repo in firstLaunchPreview.repositories" :key="repo.localPath" class="list-group-item bg-transparent px-0 py-1">
                <strong>{{ repo.name }}</strong>
                <span v-if="repo.suggestedType" class="badge text-bg-primary ms-1">{{ formatRepoType(repo.suggestedType) }}</span>
                <span class="text-body-secondary ms-2"><code>{{ repo.relativePath === '.' ? '.' : repo.relativePath }}</code></span>
                <span v-if="repo.gitHubUrl" class="text-body-secondary ms-2">• {{ repo.gitHubUrl }}</span>
              </li>
            </ul>
            <div v-if="includeDiscoveredFolders && firstLaunchPreview.folders.length > 0" class="text-body-secondary">
              Other folders: {{ firstLaunchPreview.folders.map((f) => f.name).join(', ') }}
            </div>
          </div>
        </div>

        <div class="d-flex flex-wrap justify-content-center gap-2">
          <RouterLink to="/editor?new=1" class="btn btn-outline-primary d-inline-flex align-items-center gap-1">
            <Plus :size="16" aria-hidden="true" />
            <span>Create Manually</span>
          </RouterLink>
          <button
            type="button"
            class="btn btn-outline-secondary d-inline-flex align-items-center gap-1"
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
              <h2 class="h6 text-uppercase text-body-secondary small mb-0">Projects</h2>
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

            <div v-if="store.selectedApp.rootPath" class="mt-3 pt-2 border-top d-flex flex-wrap align-items-center justify-content-between gap-2 small">
              <div class="d-flex flex-wrap align-items-center gap-2">
                <span class="text-body-secondary fw-semibold">Project Root:</span>
                <code class="text-break">{{ store.selectedApp.rootPath }}</code>
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-0 px-1"
                  aria-label="Copy project root path"
                  @click="copyValue(`root:${store.selectedApp.id}`, store.selectedApp.rootPath)"
                >
                  <Check v-if="copiedKey === `root:${store.selectedApp.id}`" :size="13" aria-hidden="true" />
                  <Copy v-else :size="13" aria-hidden="true" />
                </button>
              </div>
              <div class="d-flex flex-wrap gap-1">
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                  @click="runAction('folder', { applicationId: store.selectedApp.id, folderId: '__root__' })"
                >
                  <FolderOpen :size="13" aria-hidden="true" />
                  <span>Open Root</span>
                </button>
                <button
                  type="button"
                  class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                  @click="runAction('vsCode', { applicationId: store.selectedApp.id, folderId: '__root__' })"
                >
                  <Code2 :size="13" aria-hidden="true" />
                  <span>VS Code</span>
                </button>
                <button
                  type="button"
                  class="btn btn-outline-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                  :disabled="rediscovering"
                  @click="rediscoverSelectedProject()"
                >
                  <FolderSearch :size="13" aria-hidden="true" />
                  <span>{{ rediscovering ? 'Rediscovering...' : 'Rediscover' }}</span>
                </button>
              </div>
            </div>

            <div v-if="rediscoverResult" class="alert alert-info mt-3 mb-0 small">
              <div class="d-flex flex-wrap justify-content-between align-items-center gap-2">
                <div>
                  <strong>Rediscovery complete:</strong>
                  Found {{ newlyDiscoveredRepos.length }} new repository/repositories and {{ newlyDiscoveredFolders.length }} new folder(s).
                </div>
                <div class="d-flex gap-2">
                  <button
                    v-if="newlyDiscoveredRepos.length > 0 || newlyDiscoveredFolders.length > 0"
                    type="button"
                    class="btn btn-primary btn-sm py-0"
                    :disabled="store.saving"
                    @click="applyRediscovery()"
                  >
                    Add New Items
                  </button>
                  <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="rediscoverResult = null">
                    Dismiss
                  </button>
                </div>
              </div>
            </div>
          </div>
        </div>

        <div class="card mb-3">
          <div class="card-body">
            <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
              <h2 class="h5 mb-0 d-flex align-items-center gap-2">
                <FolderGit2 :size="18" aria-hidden="true" />
                <span>Repositories ({{ store.selectedApp.repositories.length }})</span>
              </h2>
              <RouterLink
                :to="`/editor?appId=${encodeURIComponent(store.selectedApp.id)}`"
                class="btn btn-outline-secondary btn-sm py-0 px-2"
              >
                Manage Repositories
              </RouterLink>
            </div>

            <p v-if="store.selectedApp.repositories.length === 0" class="text-body-secondary mb-0">
              No repositories configured yet.
            </p>

            <div v-else class="row g-3">
              <div v-for="repo in store.selectedApp.repositories" :key="repo.id" class="col-lg-6">
                <div class="border rounded p-3 h-100 bg-body-tertiary">
                  <div class="d-flex justify-content-between align-items-start gap-2 mb-2">
                    <div>
                      <h3 class="h6 mb-0">{{ repo.name }}</h3>
                      <span
                        v-if="repo.defaultBranch || repo.ide"
                        class="small text-body-secondary d-inline-flex align-items-center gap-1"
                      >
                        <GitBranch v-if="repo.defaultBranch" :size="13" aria-hidden="true" />
                        <span v-if="repo.defaultBranch">{{ repo.defaultBranch }}</span>
                        <span v-if="repo.defaultBranch && repo.ide">•</span>
                        <span v-if="repo.ide">IDE: {{ formatIdeName(repo.ide) }}</span>
                      </span>
                    </div>
                    <span v-if="formatRepoType(repo.type)" class="badge text-bg-primary">{{ formatRepoType(repo.type) }}</span>
                  </div>

                  <div class="small mb-2">
                    <div class="text-body-secondary">Local Path:</div>
                    <div class="d-flex align-items-center justify-content-between gap-2">
                      <code class="text-break">
                        {{ store.effectiveRepoPath(repo, store.selectedApp.rootPath).path || '(not set)' }}
                      </code>
                      <button
                        v-if="store.effectiveRepoPath(repo, store.selectedApp.rootPath).path"
                        type="button"
                        class="btn btn-outline-secondary btn-sm py-0 px-1 flex-shrink-0"
                        :aria-label="`Copy path for ${repo.name}`"
                        @click="copyValue(`repo:${repo.id}`, store.effectiveRepoPath(repo, store.selectedApp.rootPath).path)"
                      >
                        <Check v-if="copiedKey === `repo:${repo.id}`" :size="13" aria-hidden="true" />
                        <Copy v-else :size="13" aria-hidden="true" />
                      </button>
                    </div>
                    <span v-if="store.effectiveRepoPath(repo, store.selectedApp.rootPath).isOverride" class="badge text-bg-info mt-1">
                      Personal override active
                    </span>
                  </div>

                  <div class="d-flex flex-wrap gap-1 mb-2">
                    <button
                      type="button"
                      class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                      @click="runAction('vsCode', { applicationId: store.selectedApp.id, repositoryId: repo.id })"
                    >
                      <Code2 :size="13" aria-hidden="true" />
                      <span>VS Code</span>
                    </button>
                    <button
                      type="button"
                      class="btn btn-outline-primary btn-sm py-0 px-2"
                      @click="runAction('visualStudio', { applicationId: store.selectedApp.id, repositoryId: repo.id })"
                    >
                      Visual Studio
                    </button>
                    <button
                      type="button"
                      class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                      @click="runAction('terminal', { applicationId: store.selectedApp.id, repositoryId: repo.id })"
                    >
                      <Terminal :size="13" aria-hidden="true" />
                      <span>Terminal</span>
                    </button>
                    <button
                      type="button"
                      class="btn btn-outline-secondary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                      @click="runAction('folder', { applicationId: store.selectedApp.id, repositoryId: repo.id })"
                    >
                      <FolderOpen :size="13" aria-hidden="true" />
                      <span>Folder</span>
                    </button>
                    <button
                      type="button"
                      class="btn btn-outline-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                      :disabled="scanningRepoIds[repo.id]"
                      @click="scanRepo(repo.id)"
                    >
                      <FolderSearch :size="13" aria-hidden="true" />
                      <span>{{ scanningRepoIds[repo.id] ? 'Scanning...' : 'Scan' }}</span>
                    </button>
                  </div>

                  <div v-if="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)" class="d-flex flex-wrap gap-1 mb-2">
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.repo"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-link btn-sm py-0 px-1"
                    >
                      GitHub Repo
                    </a>
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.pullRequests"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-link btn-sm py-0 px-1"
                    >
                      PRs
                    </a>
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.branch"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-link btn-sm py-0 px-1"
                    >
                      Branch
                    </a>
                    <a
                      :href="buildGitHubLinks(repo.gitHubUrl, repo.defaultBranch)!.actions"
                      target="_blank"
                      rel="noopener noreferrer"
                      class="btn btn-link btn-sm py-0 px-1"
                    >
                      Actions
                    </a>
                  </div>

                  <div v-if="repo.commands.length > 0" class="mt-2 pt-2 border-top">
                    <div class="small fw-semibold mb-1">Saved Commands</div>
                    <div class="d-flex flex-wrap gap-1">
                      <button
                        v-for="cmd in repo.commands"
                        :key="cmd.id"
                        type="button"
                        class="btn btn-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                        @click="startProjectOrCommand({ repositoryId: repo.id, commandId: cmd.id })"
                      >
                        <Play :size="12" aria-hidden="true" />
                        <span>{{ cmd.label }}</span>
                      </button>
                    </div>
                  </div>

                  <div v-if="scanResults[repo.id]" class="mt-2 pt-2 border-top">
                    <div class="small fw-semibold mb-1">Discovered Projects</div>
                    <div v-if="!scanResults[repo.id].dotNetCheck.isSatisfied && scanResults[repo.id].dotNetCheck.message" class="alert alert-warning py-1 px-2 small mb-2">
                      {{ scanResults[repo.id].dotNetCheck.message }}
                    </div>
                    <div v-if="!scanResults[repo.id].nodeTool.available" class="alert alert-warning py-1 px-2 small mb-2">
                      {{ scanResults[repo.id].nodeTool.note ?? 'Node.js was not found.' }}
                    </div>

                    <p v-if="scanResults[repo.id].projects.length === 0" class="small text-body-secondary mb-0">
                      No .sln, .csproj, package.json, or .sqlproj files found up to depth 4.
                    </p>

                    <ul v-else class="list-group list-group-flush small">
                      <li
                        v-for="proj in scanResults[repo.id].projects"
                        :key="proj.filePath"
                        class="list-group-item px-0 py-1 bg-transparent"
                      >
                        <div class="d-flex flex-wrap justify-content-between align-items-center gap-2">
                          <div>
                            <strong>{{ proj.name }}</strong>
                            <span class="badge text-bg-light border ms-1">{{ proj.kind }}</span>
                            <div v-if="proj.note" class="text-body-secondary">{{ proj.note }}</div>
                          </div>

                          <div class="d-flex flex-wrap gap-1">
                            <button
                              v-if="proj.kind === 'solution' || proj.kind === 'dotnetFrameworkMvc' || proj.kind === 'dotnetFramework' || proj.kind === 'dotnetLibrary' || proj.kind === 'dotnetTest' || proj.kind === 'dotnetProject'"
                              type="button"
                              class="btn btn-outline-primary btn-sm py-0 px-2"
                              @click="runAction('visualStudio', { applicationId: store.selectedApp.id, repositoryId: repo.id, projectPath: proj.filePath })"
                            >
                              Open VS
                            </button>
                            <button
                              v-if="proj.canRun && proj.kind !== 'packageJson'"
                              type="button"
                              class="btn btn-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                              @click="startProjectOrCommand({ repositoryId: repo.id, projectPath: proj.filePath })"
                            >
                              <Play :size="12" aria-hidden="true" />
                              <span>Run</span>
                            </button>
                            <template v-if="proj.kind === 'packageJson'">
                              <button
                                v-for="script in proj.scripts"
                                :key="script"
                                type="button"
                                class="btn btn-success btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                                @click="startProjectOrCommand({ repositoryId: repo.id, projectPath: proj.filePath, scriptName: script })"
                              >
                                <Play :size="12" aria-hidden="true" />
                                <span>{{ proj.packageManager ?? 'npm' }}: {{ script }}</span>
                              </button>
                            </template>
                          </div>
                        </div>
                      </li>
                    </ul>
                  </div>
                </div>
              </div>
            </div>

            <div v-if="store.selectedApp.folders && store.selectedApp.folders.length > 0" class="mt-4 pt-3 border-top">
              <h3 class="h6 mb-2 d-flex align-items-center gap-2">
                <Folder :size="16" aria-hidden="true" />
                <span>Project Folders ({{ store.selectedApp.folders.length }})</span>
              </h3>
              <div class="row g-2">
                <div v-for="folder in store.selectedApp.folders" :key="folder.id" class="col-md-6">
                  <div class="border rounded p-2 bg-body-tertiary d-flex flex-wrap justify-content-between align-items-center gap-2">
                    <div class="small">
                      <div class="d-flex align-items-center gap-2">
                        <strong>{{ folder.name }}</strong>
                        <span class="badge text-bg-light border text-uppercase">{{ folder.kind || 'folder' }}</span>
                      </div>
                      <code class="text-break">{{ resolvePathUnderRoot(store.selectedApp.rootPath, folder.localPath) }}</code>
                      <div v-if="folder.notes" class="text-body-secondary">{{ folder.notes }}</div>
                    </div>
                    <div class="d-flex gap-1">
                      <button
                        type="button"
                        class="btn btn-outline-secondary btn-sm py-0 px-2"
                        @click="runAction('folder', { applicationId: store.selectedApp.id, folderId: folder.id })"
                      >
                        Folder
                      </button>
                      <button
                        type="button"
                        class="btn btn-outline-primary btn-sm py-0 px-2"
                        @click="runAction('vsCode', { applicationId: store.selectedApp.id, folderId: folder.id })"
                      >
                        VS Code
                      </button>
                      <button
                        type="button"
                        class="btn btn-outline-secondary btn-sm py-0 px-2"
                        @click="runAction('terminal', { applicationId: store.selectedApp.id, folderId: folder.id })"
                      >
                        Terminal
                      </button>
                    </div>
                  </div>
                </div>
              </div>
            </div>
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
                      <div class="card-body d-flex flex-column">
                        <div class="d-flex justify-content-between align-items-start gap-2 mb-2">
                          <h3 class="h6 mb-0">{{ res.label }}</h3>
                          <span class="badge text-bg-light border text-uppercase">{{ res.kind }}</span>
                        </div>

                        <dl class="row small mb-2">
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

                        <p v-if="res.notes" class="small text-body-secondary mt-auto mb-2 border-top pt-2">
                          {{ res.notes }}
                        </p>

                        <div class="d-flex flex-wrap gap-2 mt-auto pt-2 border-top">
                          <button
                            v-if="res.kind === 'url' || (res.kind === 'cloud' && res.fields.portalUrl)"
                            type="button"
                            class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                            @click="runAction('url', { applicationId: store.selectedApp.id, environmentId: store.selectedEnvironment.id, resourceId: res.id })"
                          >
                            <ExternalLink :size="13" aria-hidden="true" />
                            <span>{{ res.kind === 'cloud' ? 'Open Portal' : 'Open URL' }}</span>
                          </button>

                          <button
                            v-if="res.kind === 'sql'"
                            type="button"
                            class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                            @click="runAction('ssms', { applicationId: store.selectedApp.id, environmentId: store.selectedEnvironment.id, resourceId: res.id })"
                          >
                            <Database :size="13" aria-hidden="true" />
                            <span>Open SSMS</span>
                          </button>

                          <template v-if="res.kind === 'server'">
                            <button
                              type="button"
                              class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                              @click="runAction('rdp', { applicationId: store.selectedApp.id, environmentId: store.selectedEnvironment.id, resourceId: res.id })"
                            >
                              <Monitor :size="13" aria-hidden="true" />
                              <span>Remote Desktop</span>
                            </button>
                            <button
                              type="button"
                              class="btn btn-outline-secondary btn-sm py-0 px-2"
                              @click="runAction('iis', { applicationId: store.selectedApp.id, environmentId: store.selectedEnvironment.id, resourceId: res.id })"
                            >
                              IIS Manager
                            </button>
                            <button
                              v-if="res.fields.physicalPath"
                              type="button"
                              class="btn btn-outline-secondary btn-sm py-0 px-2"
                              @click="runAction('folder', { applicationId: store.selectedApp.id, environmentId: store.selectedEnvironment.id, resourceId: res.id })"
                            >
                              Open Path
                            </button>
                          </template>

                          <button
                            v-if="res.kind === 'folder'"
                            type="button"
                            class="btn btn-outline-primary btn-sm py-0 px-2 d-inline-flex align-items-center gap-1"
                            @click="runAction('folder', { applicationId: store.selectedApp.id, environmentId: store.selectedEnvironment.id, resourceId: res.id })"
                          >
                            <FolderOpen :size="13" aria-hidden="true" />
                            <span>Open Folder</span>
                          </button>
                        </div>
                      </div>
                    </div>
                  </div>
                </div>
              </div>
            </div>
          </template>
        </div>
      </section>
    </div>

    <ConfirmDialog
      :open="Boolean(prodConfirm?.open)"
      title="Confirm Production Action"
      :message="prodConfirm?.message ?? ''"
      confirm-label="Proceed"
      :danger="true"
      @confirm="confirmProductionAction()"
      @cancel="prodConfirm = null"
    />
  </div>
</template>
