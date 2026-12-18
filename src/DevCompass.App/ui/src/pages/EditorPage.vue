<script setup lang="ts">
import { computed, nextTick, ref, watch } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { FolderOpen, Plus, Save, Trash2 } from '@lucide/vue';
import ConfirmDialog from '../components/ConfirmDialog.vue';
import * as configApi from '../api/configApi';
import { formatError, useCompassStore } from '../stores/compassStore';
import {
  createGuid,
  isSafeHttpUrl,
  RESOURCE_FIELD_TEMPLATES,
  type ApplicationRecord,
  type EnvironmentRecord,
  type RepoType,
  type RepositoryRecord,
  type ResourceKind,
  type ResourceRecord
} from '../types/config';

const store = useCompassStore();
const route = useRoute();
const router = useRouter();

const isNewMode = ref(true);
const draft = ref<ApplicationRecord>(createBlankApp());
const tagsText = ref('');
const validationErrors = ref<string[]>([]);
const saveError = ref<string | null>(null);
const conflictOccurred = ref(false);
const deleteDialogOpen = ref(false);
const errorSummaryRef = ref<HTMLDivElement | null>(null);
const customFieldKey = ref<Record<string, string>>({});
const customFieldVal = ref<Record<string, string>>({});

function createBlankApp(): ApplicationRecord {
  return {
    id: createGuid(),
    name: '',
    description: '',
    tags: [],
    notes: '',
    repositories: [],
    environments: [
      { id: createGuid(), name: 'DEV', order: 1, isProduction: false, resources: [] },
      { id: createGuid(), name: 'QA', order: 2, isProduction: false, resources: [] },
      { id: createGuid(), name: 'PROD', order: 3, isProduction: true, resources: [] }
    ]
  };
}

function loadFromSelection(): void {
  validationErrors.value = [];
  saveError.value = null;
  conflictOccurred.value = false;

  const queryNew = route.query.new === '1';
  const queryAppId = typeof route.query.appId === 'string' ? route.query.appId : null;

  if (queryNew) {
    isNewMode.value = true;
    draft.value = createBlankApp();
    tagsText.value = '';
    return;
  }

  const targetId = queryAppId ?? store.selectedAppId;
  const existing = targetId ? store.applications.find((a) => a.id === targetId) : undefined;
  if (existing) {
    isNewMode.value = false;
    draft.value = JSON.parse(JSON.stringify(existing)) as ApplicationRecord;
    tagsText.value = existing.tags.join(', ');
  } else {
    isNewMode.value = true;
    draft.value = createBlankApp();
    tagsText.value = '';
  }
}

watch(
  [() => route.query.appId, () => route.query.new, () => store.applications.length],
  () => {
    loadFromSelection();
  },
  { immediate: true }
);

const appNameError = computed(() => {
  if (!draft.value.name.trim()) return 'Application name is required.';
  const duplicate = store.applications.some(
    (a) =>
      a.id !== draft.value.id &&
      a.name.trim().toLowerCase() === draft.value.name.trim().toLowerCase()
  );
  return duplicate ? 'An application with this name already exists.' : null;
});

function startNew(): void {
  void router.push('/editor?new=1');
}

function switchToApp(appId: string): void {
  void router.push(`/editor?appId=${encodeURIComponent(appId)}`);
}

function addRepository(presetType: RepoType): void {
  const defaultLabels: Record<string, string> = {
    backend: 'Backend',
    frontend: 'Frontend',
    sql: 'SQL'
  };
  const defaultIde =
    presetType === 'backend' ? 'visualStudio' : presetType === 'sql' ? 'ssms' : 'vsCode';

  const newRepo: RepositoryRecord = {
    id: createGuid(),
    name: defaultLabels[presetType] ?? 'Repository',
    type: presetType,
    gitHubUrl: '',
    defaultBranch: 'main',
    localPath: '',
    ide: defaultIde,
    commands: []
  };
  draft.value.repositories.push(newRepo);
}

function removeRepository(index: number): void {
  draft.value.repositories.splice(index, 1);
}

async function browseRepoFolder(repo: RepositoryRecord): Promise<void> {
  try {
    const result = await configApi.pickFolder(repo.localPath || undefined);
    if (!result.cancelled && result.path) {
      repo.localPath = result.path;
    }
  } catch (err) {
    saveError.value = formatError(err, 'Could not open folder picker.');
  }
}

function addCommand(repo: RepositoryRecord): void {
  repo.commands.push({
    id: createGuid(),
    label: 'Run',
    executable: repo.type === 'frontend' ? 'npm' : 'dotnet',
    arguments: repo.type === 'frontend' ? ['run', 'dev'] : ['run'],
    workingDirectory: ''
  });
}

function addEnvironment(): void {
  const nextOrder = draft.value.environments.length + 1;
  draft.value.environments.push({
    id: createGuid(),
    name: `ENV${nextOrder}`,
    order: nextOrder,
    isProduction: false,
    resources: []
  });
}

function removeEnvironment(index: number): void {
  draft.value.environments.splice(index, 1);
}

function addResource(env: EnvironmentRecord, kind: ResourceKind): void {
  const fields: Record<string, string> = {};
  for (const key of RESOURCE_FIELD_TEMPLATES[kind]) {
    fields[key] = '';
  }
  env.resources.push({
    id: createGuid(),
    kind,
    label: kind === 'other' ? 'Custom item' : `${kind.toUpperCase()} resource`,
    fields,
    notes: ''
  });
}

function removeResource(env: EnvironmentRecord, index: number): void {
  env.resources.splice(index, 1);
}

function changeResourceKind(res: ResourceRecord, nextKind: ResourceKind): void {
  res.kind = nextKind;
  for (const key of RESOURCE_FIELD_TEMPLATES[nextKind]) {
    if (!(key in res.fields)) {
      res.fields[key] = '';
    }
  }
}

function addCustomField(res: ResourceRecord): void {
  const key = (customFieldKey.value[res.id] ?? '').trim();
  const val = (customFieldVal.value[res.id] ?? '').trim();
  if (!key) return;
  res.fields[key] = val;
  customFieldKey.value[res.id] = '';
  customFieldVal.value[res.id] = '';
}

function removeField(res: ResourceRecord, key: string): void {
  delete res.fields[key];
}

function validateForm(): string[] {
  const errors: string[] = [];
  if (appNameError.value) {
    errors.push(appNameError.value);
  }

  for (const repo of draft.value.repositories) {
    if (!repo.name.trim()) {
      errors.push('Every repository must have a name.');
    }
    if (repo.gitHubUrl.trim() && !isSafeHttpUrl(repo.gitHubUrl)) {
      errors.push(`Repository "${repo.name || 'unnamed'}" GitHub URL must use http or https.`);
    }
    for (const cmd of repo.commands) {
      if (!cmd.label.trim()) {
        errors.push(`Command in repository "${repo.name}" requires a label.`);
      }
    }
  }

  const seenEnvs = new Set<string>();
  for (const env of draft.value.environments) {
    const envName = env.name.trim();
    if (!envName) {
      errors.push('Every environment must have a name.');
    } else if (seenEnvs.has(envName.toLowerCase())) {
      errors.push(`Duplicate environment name "${envName}".`);
    } else {
      seenEnvs.add(envName.toLowerCase());
    }

    for (const res of env.resources) {
      if (!res.label.trim()) {
        errors.push(`Resource in "${envName || 'environment'}" requires a label.`);
      }
      if (res.kind === 'url' && res.fields.url?.trim() && !isSafeHttpUrl(res.fields.url)) {
        errors.push(`Resource "${res.label}" URL must start with http:// or https://.`);
      }
      if (res.kind === 'cloud' && res.fields.portalUrl?.trim() && !isSafeHttpUrl(res.fields.portalUrl)) {
        errors.push(`Resource "${res.label}" Portal URL must start with http:// or https://.`);
      }
    }
  }

  return errors;
}

async function handleSubmit(): Promise<void> {
  saveError.value = null;
  conflictOccurred.value = false;

  const errors = validateForm();
  validationErrors.value = errors;
  if (errors.length > 0) {
    await nextTick();
    errorSummaryRef.value?.focus();
    return;
  }

  const payload: ApplicationRecord = {
    ...draft.value,
    name: draft.value.name.trim(),
    description: draft.value.description.trim(),
    notes: draft.value.notes.trim(),
    tags: tagsText.value
      .split(',')
      .map((t) => t.trim())
      .filter(Boolean)
  };

  try {
    const saved = await store.saveApplication(payload, isNewMode.value);
    isNewMode.value = false;
    await router.push('/');
    void saved;
  } catch (err) {
    const msg = formatError(err, 'Failed to save application.');
    saveError.value = msg;
    if (msg.toLowerCase().includes('conflict')) {
      conflictOccurred.value = true;
    }
  }
}

async function confirmDelete(): Promise<void> {
  deleteDialogOpen.value = false;
  try {
    await store.removeApplication(draft.value.id);
    await router.push('/');
  } catch (err) {
    saveError.value = formatError(err, 'Failed to delete application.');
  }
}

async function reloadAfterConflict(): Promise<void> {
  await store.loadAll();
  loadFromSelection();
}
</script>

<template>
  <section class="container-lg py-4">
    <div class="d-flex flex-wrap align-items-center justify-content-between gap-2 mb-3">
      <h1 class="h3 mb-0">{{ isNewMode ? 'New Application' : `Edit: ${draft.name || 'Application'}` }}</h1>
      <div class="d-flex flex-wrap align-items-center gap-2">
        <label for="editor-app-select" class="visually-hidden">Select application to edit</label>
        <select
          id="editor-app-select"
          class="form-select form-select-sm"
          style="inline-size: auto"
          :value="isNewMode ? '' : draft.id"
          @change="(e) => { const v = (e.target as HTMLSelectElement).value; if (v) switchToApp(v); }"
        >
          <option value="" disabled>Select existing app...</option>
          <option v-for="app in store.applications" :key="app.id" :value="app.id">
            {{ app.name }}
          </option>
        </select>

        <button type="button" class="btn btn-outline-primary btn-sm d-inline-flex align-items-center gap-1" @click="startNew()">
          <Plus :size="15" aria-hidden="true" />
          <span>New App</span>
        </button>
      </div>
    </div>

    <div
      v-if="validationErrors.length > 0"
      ref="errorSummaryRef"
      tabindex="-1"
      class="alert alert-danger"
      role="alert"
    >
      <h2 class="h6 mb-2">Please fix the following before saving:</h2>
      <ul class="mb-0">
        <li v-for="err in validationErrors" :key="err">{{ err }}</li>
      </ul>
    </div>

    <div v-if="saveError" class="alert alert-danger d-flex flex-wrap justify-content-between align-items-center gap-2" role="alert">
      <span>{{ saveError }}</span>
      <button v-if="conflictOccurred" type="button" class="btn btn-light btn-sm" @click="reloadAfterConflict()">
        Reload Latest Config
      </button>
    </div>

    <form novalidate @submit.prevent="handleSubmit">
      <div class="card mb-4">
        <div class="card-body">
          <h2 class="h5 mb-3">Application Details</h2>
          <div class="row g-3">
            <div class="col-md-6">
              <label for="app-name" class="form-label">Name <span aria-hidden="true">*</span></label>
              <input
                id="app-name"
                v-model="draft.name"
                type="text"
                class="form-control"
                required
                :aria-invalid="Boolean(appNameError) && validationErrors.length > 0"
              />
            </div>
            <div class="col-md-6">
              <label for="app-tags" class="form-label">Tags (comma-separated)</label>
              <input id="app-tags" v-model="tagsText" type="text" class="form-control" placeholder="web, internal, dotnet" />
            </div>
            <div class="col-12">
              <label for="app-desc" class="form-label">Description</label>
              <input id="app-desc" v-model="draft.description" type="text" class="form-control" />
            </div>
            <div class="col-12">
              <label for="app-notes" class="form-label">Notes</label>
              <textarea id="app-notes" v-model="draft.notes" rows="2" class="form-control" />
            </div>
          </div>
        </div>
      </div>

      <div class="card mb-4">
        <div class="card-body">
          <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
            <h2 class="h5 mb-0">Repositories (Backend / Frontend / SQL)</h2>
            <div class="d-flex flex-wrap gap-2">
              <button type="button" class="btn btn-outline-primary btn-sm" @click="addRepository('backend')">+ Backend</button>
              <button type="button" class="btn btn-outline-primary btn-sm" @click="addRepository('frontend')">+ Frontend</button>
              <button type="button" class="btn btn-outline-primary btn-sm" @click="addRepository('sql')">+ SQL</button>
            </div>
          </div>

          <p v-if="draft.repositories.length === 0" class="text-body-secondary mb-0">
            No repositories added yet. Use the buttons above to add Backend, Frontend, or SQL repositories.
          </p>

          <div v-for="(repo, rIdx) in draft.repositories" :key="repo.id" class="border rounded p-3 mb-3 bg-body-tertiary">
            <div class="d-flex justify-content-between align-items-center mb-2">
              <strong>Repository #{{ rIdx + 1 }}</strong>
              <button type="button" class="btn btn-outline-danger btn-sm" @click="removeRepository(rIdx)">Remove</button>
            </div>

            <div class="row g-2">
              <div class="col-md-4">
                <label :for="`repo-name-${repo.id}`" class="form-label small">Name</label>
                <input :id="`repo-name-${repo.id}`" v-model="repo.name" type="text" class="form-control form-control-sm" required />
              </div>
              <div class="col-md-3">
                <label :for="`repo-type-${repo.id}`" class="form-label small">Type</label>
                <select :id="`repo-type-${repo.id}`" v-model="repo.type" class="form-select form-select-sm">
                  <option value="backend">Backend</option>
                  <option value="frontend">Frontend</option>
                  <option value="sql">SQL</option>
                  <option value="api">API</option>
                  <option value="ui">UI</option>
                  <option value="other">Other</option>
                </select>
              </div>
              <div class="col-md-3">
                <label :for="`repo-ide-${repo.id}`" class="form-label small">IDE</label>
                <select :id="`repo-ide-${repo.id}`" v-model="repo.ide" class="form-select form-select-sm">
                  <option value="visualStudio">Visual Studio</option>
                  <option value="vsCode">VS Code</option>
                  <option value="ssms">SSMS</option>
                  <option value="none">None</option>
                </select>
              </div>
              <div class="col-md-2">
                <label :for="`repo-branch-${repo.id}`" class="form-label small">Branch</label>
                <input :id="`repo-branch-${repo.id}`" v-model="repo.defaultBranch" type="text" class="form-control form-control-sm" />
              </div>
              <div class="col-md-6">
                <label :for="`repo-path-${repo.id}`" class="form-label small">Local Folder</label>
                <div class="input-group input-group-sm">
                  <input :id="`repo-path-${repo.id}`" v-model="repo.localPath" type="text" class="form-control" />
                  <button type="button" class="btn btn-outline-secondary d-inline-flex align-items-center gap-1" @click="browseRepoFolder(repo)">
                    <FolderOpen :size="14" aria-hidden="true" />
                    <span>Browse</span>
                  </button>
                </div>
              </div>
              <div class="col-md-6">
                <label :for="`repo-gh-${repo.id}`" class="form-label small">GitHub URL</label>
                <input :id="`repo-gh-${repo.id}`" v-model="repo.gitHubUrl" type="url" class="form-control form-control-sm" placeholder="https://github.com/org/repo" />
              </div>
            </div>

            <div class="mt-3">
              <div class="d-flex justify-content-between align-items-center mb-1">
                <span class="small fw-semibold">Run Commands</span>
                <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addCommand(repo)">+ Command</button>
              </div>
              <div v-for="(cmd, cIdx) in repo.commands" :key="cmd.id" class="row g-2 align-items-end mb-2">
                <div class="col-md-3">
                  <label :for="`cmd-lbl-${cmd.id}`" class="form-label small mb-0">Label</label>
                  <input :id="`cmd-lbl-${cmd.id}`" v-model="cmd.label" type="text" class="form-control form-control-sm" />
                </div>
                <div class="col-md-3">
                  <label :for="`cmd-exe-${cmd.id}`" class="form-label small mb-0">Executable</label>
                  <input :id="`cmd-exe-${cmd.id}`" v-model="cmd.executable" type="text" class="form-control form-control-sm" />
                </div>
                <div class="col-md-5">
                  <label :for="`cmd-args-${cmd.id}`" class="form-label small mb-0">Arguments (space-separated)</label>
                  <input
                    :id="`cmd-args-${cmd.id}`"
                    type="text"
                    class="form-control form-control-sm"
                    :value="cmd.arguments.join(' ')"
                    @input="(e) => { cmd.arguments = (e.target as HTMLInputElement).value.trim().split(/\s+/).filter(Boolean); }"
                  />
                </div>
                <div class="col-md-1">
                  <button type="button" class="btn btn-outline-danger btn-sm w-100" aria-label="Remove command" @click="repo.commands.splice(cIdx, 1)">
                    ×
                  </button>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="card mb-4">
        <div class="card-body">
          <div class="d-flex flex-wrap justify-content-between align-items-center gap-2 mb-3">
            <h2 class="h5 mb-0">Environments &amp; Resources</h2>
            <button type="button" class="btn btn-outline-primary btn-sm" @click="addEnvironment()">+ Environment</button>
          </div>

          <div v-for="(env, eIdx) in draft.environments" :key="env.id" class="border rounded p-3 mb-3">
            <div class="row g-2 align-items-end mb-3">
              <div class="col-md-4">
                <label :for="`env-name-${env.id}`" class="form-label small">Environment Name</label>
                <input :id="`env-name-${env.id}`" v-model="env.name" type="text" class="form-control form-control-sm" />
              </div>
              <div class="col-md-2">
                <label :for="`env-order-${env.id}`" class="form-label small">Order</label>
                <input :id="`env-order-${env.id}`" v-model.number="env.order" type="number" class="form-control form-control-sm" />
              </div>
              <div class="col-md-4">
                <div class="form-check">
                  <input :id="`env-prod-${env.id}`" v-model="env.isProduction" type="checkbox" class="form-check-input" />
                  <label :for="`env-prod-${env.id}`" class="form-check-label small text-danger fw-semibold">
                    Production environment
                  </label>
                </div>
              </div>
              <div class="col-md-2 text-end">
                <button type="button" class="btn btn-outline-danger btn-sm" @click="removeEnvironment(eIdx)">Remove Env</button>
              </div>
            </div>

            <div class="d-flex flex-wrap gap-1 mb-2">
              <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'url')">+ URL</button>
              <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'sql')">+ SQL</button>
              <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'server')">+ Server</button>
              <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'folder')">+ Folder</button>
              <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'cloud')">+ Cloud</button>
              <button type="button" class="btn btn-outline-secondary btn-sm py-0" @click="addResource(env, 'other')">+ Other</button>
            </div>

            <div v-for="(res, resIdx) in env.resources" :key="res.id" class="border rounded p-2 mb-2 bg-body-tertiary">
              <div class="row g-2 align-items-end mb-2">
                <div class="col-md-3">
                  <label :for="`res-kind-${res.id}`" class="form-label small mb-0">Kind</label>
                  <select
                    :id="`res-kind-${res.id}`"
                    class="form-select form-select-sm"
                    :value="res.kind"
                    @change="(e) => changeResourceKind(res, (e.target as HTMLSelectElement).value as ResourceKind)"
                  >
                    <option value="url">url</option>
                    <option value="sql">sql</option>
                    <option value="server">server</option>
                    <option value="folder">folder</option>
                    <option value="cloud">cloud</option>
                    <option value="other">other</option>
                  </select>
                </div>
                <div class="col-md-7">
                  <label :for="`res-label-${res.id}`" class="form-label small mb-0">Label</label>
                  <input :id="`res-label-${res.id}`" v-model="res.label" type="text" class="form-control form-control-sm" />
                </div>
                <div class="col-md-2 text-end">
                  <button type="button" class="btn btn-outline-danger btn-sm" @click="removeResource(env, resIdx)">Remove</button>
                </div>
              </div>

              <div class="row g-2">
                <div v-for="(_, fKey) in res.fields" :key="fKey" class="col-md-6">
                  <div class="d-flex justify-content-between align-items-center">
                    <label :for="`res-f-${res.id}-${fKey}`" class="form-label small mb-0">{{ fKey }}</label>
                    <button
                      type="button"
                      class="btn btn-link btn-sm text-danger p-0 text-decoration-none"
                      @click="removeField(res, String(fKey))"
                    >
                      remove
                    </button>
                  </div>
                  <input
                    :id="`res-f-${res.id}-${fKey}`"
                    v-model="res.fields[fKey]"
                    type="text"
                    class="form-control form-control-sm"
                  />
                </div>
              </div>

              <div class="row g-2 align-items-end mt-1">
                <div class="col-md-4">
                  <label :for="`cf-k-${res.id}`" class="form-label small mb-0">Custom Field Key</label>
                  <input :id="`cf-k-${res.id}`" v-model="customFieldKey[res.id]" type="text" class="form-control form-control-sm" placeholder="e.g. teamChannel" />
                </div>
                <div class="col-md-6">
                  <label :for="`cf-v-${res.id}`" class="form-label small mb-0">Value</label>
                  <input :id="`cf-v-${res.id}`" v-model="customFieldVal[res.id]" type="text" class="form-control form-control-sm" />
                </div>
                <div class="col-md-2">
                  <button type="button" class="btn btn-outline-secondary btn-sm w-100" @click="addCustomField(res)">Add Field</button>
                </div>
              </div>
            </div>
          </div>
        </div>
      </div>

      <div class="d-flex flex-wrap justify-content-between gap-2">
        <button
          v-if="!isNewMode"
          type="button"
          class="btn btn-outline-danger d-inline-flex align-items-center gap-1"
          :disabled="store.saving"
          @click="deleteDialogOpen = true"
        >
          <Trash2 :size="16" aria-hidden="true" />
          <span>Delete Application</span>
        </button>
        <span v-else />

        <div class="d-flex gap-2">
          <button type="button" class="btn btn-outline-secondary" @click="router.push('/')">Cancel</button>
          <button type="submit" class="btn btn-primary d-inline-flex align-items-center gap-1" :disabled="store.saving">
            <Save :size="16" aria-hidden="true" />
            <span>{{ store.saving ? 'Saving...' : 'Save Application' }}</span>
          </button>
        </div>
      </div>
    </form>

    <ConfirmDialog
      :open="deleteDialogOpen"
      title="Delete Application"
      :message="`Delete '${draft.name}' from DevCompass? A backup of config.json will be created before saving.`"
      confirm-label="Delete"
      :danger="true"
      @confirm="confirmDelete()"
      @cancel="deleteDialogOpen = false"
    />
  </section>
</template>
