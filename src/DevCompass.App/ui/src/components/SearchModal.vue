<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, ref, watch } from 'vue';
import { useRouter } from 'vue-router';
import { Folder, FolderGit2, Layers, Search, Server } from '@lucide/vue';
import { useCompassStore } from '../stores/compassStore';
import { resolvePathUnderRoot } from '../types/config';

interface SearchResultItem {
  key: string;
  category: 'Project' | 'Repository' | 'Folder' | 'Resource';
  title: string;
  subtitle: string;
  appId: string;
  envId?: string;
}

const store = useCompassStore();
const router = useRouter();
const dialogRef = ref<HTMLDialogElement | null>(null);
const inputRef = ref<HTMLInputElement | null>(null);
const query = ref('');

const results = computed<SearchResultItem[]>(() => {
  const q = query.value.trim().toLowerCase();
  const items: SearchResultItem[] = [];

  for (const app of store.applications) {
    const appText = `${app.name} ${app.description} ${app.rootPath ?? ''} ${app.tags.join(' ')} ${app.notes}`.toLowerCase();
    if (!q || appText.includes(q)) {
      items.push({
        key: `app:${app.id}`,
        category: 'Project',
        title: app.name,
        subtitle: app.description || app.rootPath || (app.tags.length ? app.tags.join(', ') : 'Project'),
        appId: app.id
      });
    }

    for (const repo of app.repositories) {
      const effectivePath = store.effectiveRepoPath(repo, app.rootPath).path;
      const repoText = `${repo.name} ${repo.type} ${effectivePath} ${repo.gitHubUrl}`.toLowerCase();
      if (!q || repoText.includes(q)) {
        items.push({
          key: `repo:${app.id}:${repo.id}`,
          category: 'Repository',
          title: `${app.name} — ${repo.name}`,
          subtitle: `${repo.type || 'repository'}${effectivePath ? ` • ${effectivePath}` : ''}`,
          appId: app.id
        });
      }
    }

    for (const folder of app.folders ?? []) {
      const effectiveFolderPath = app.rootPath ? resolvePathUnderRoot(app.rootPath, folder.localPath) : folder.localPath;
      const folderText = `${folder.name} ${folder.kind} ${effectiveFolderPath} ${folder.notes}`.toLowerCase();
      if (!q || folderText.includes(q)) {
        items.push({
          key: `folder:${app.id}:${folder.id}`,
          category: 'Folder',
          title: `${app.name} — ${folder.name}`,
          subtitle: `${folder.kind || 'folder'}${effectiveFolderPath ? ` • ${effectiveFolderPath}` : ''}`,
          appId: app.id
        });
      }
    }

    for (const env of app.environments) {
      for (const res of env.resources) {
        const fieldsText = Object.entries(res.fields)
          .map(([k, v]) => `${k} ${v}`)
          .join(' ');
        const resText = `${res.label} ${res.kind} ${fieldsText} ${res.notes} ${env.name}`.toLowerCase();
        if (!q || resText.includes(q)) {
          const summaryField = Object.values(res.fields).find((v) => v.trim().length > 0) ?? res.kind;
          items.push({
            key: `res:${app.id}:${env.id}:${res.id}`,
            category: 'Resource',
            title: `${app.name} (${env.name}) — ${res.label}`,
            subtitle: `${res.kind}: ${summaryField}`,
            appId: app.id,
            envId: env.id
          });
        }
      }
    }
  }

  return items.slice(0, 30);
});

watch(
  () => store.searchOpen,
  async (open) => {
    const dialog = dialogRef.value;
    if (!dialog) return;

    if (open) {
      query.value = '';
      if (!dialog.open) {
        dialog.showModal();
      }
      await nextTick();
      inputRef.value?.focus();
    } else if (dialog.open) {
      dialog.close();
    }
  }
);

function closeModal(): void {
  store.searchOpen = false;
}

async function selectResult(item: SearchResultItem): Promise<void> {
  await store.selectApplication(item.appId, item.envId);
  closeModal();
  if (router.currentRoute.value.path !== '/') {
    await router.push('/');
  }
}

function handleKeydown(event: KeyboardEvent): void {
  if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
    event.preventDefault();
    store.searchOpen = !store.searchOpen;
  }
}

onMounted(() => {
  window.addEventListener('keydown', handleKeydown);
});

onUnmounted(() => {
  window.removeEventListener('keydown', handleKeydown);
});
</script>

<template>
  <dialog
    ref="dialogRef"
    class="dc-dialog"
    aria-labelledby="global-search-title"
    @cancel.prevent="closeModal()"
  >
    <div class="p-3 border-bottom d-flex align-items-center justify-content-between gap-2">
      <div class="d-flex align-items-center gap-2">
        <Search :size="18" aria-hidden="true" />
        <h2 id="global-search-title" class="h5 mb-0">Search Applications, Repositories &amp; Resources</h2>
      </div>
      <button type="button" class="btn-close" aria-label="Close search" @click="closeModal()" />
    </div>

    <div class="p-3">
      <search>
        <label for="global-search-input" class="visually-hidden">Search across DevCompass</label>
        <input
          id="global-search-input"
          ref="inputRef"
          v-model="query"
          type="search"
          class="form-control"
          placeholder="Type app name, server, database, URL, or repo path..."
          autocorrect="off"
          autocapitalize="none"
          spellcheck="false"
        />
      </search>

      <div class="mt-3 overflow-auto" style="max-block-size: 55dvh">
        <p v-if="results.length === 0" class="text-body-secondary mb-0">
          No matching applications, repositories, or resources found.
        </p>
        <ul v-else class="list-group">
          <li v-for="item in results" :key="item.key" class="list-group-item p-0">
            <button
              type="button"
              class="btn btn-link text-start text-decoration-none w-100 p-2 d-flex align-items-start gap-2"
              @click="selectResult(item)"
            >
              <Layers v-if="item.category === 'Project'" :size="16" aria-hidden="true" class="mt-1 flex-shrink-0" />
              <FolderGit2 v-else-if="item.category === 'Repository'" :size="16" aria-hidden="true" class="mt-1 flex-shrink-0" />
              <Folder v-else-if="item.category === 'Folder'" :size="16" aria-hidden="true" class="mt-1 flex-shrink-0" />
              <Server v-else :size="16" aria-hidden="true" class="mt-1 flex-shrink-0" />
              <span class="flex-grow-1">
                <span class="d-block fw-semibold text-body">{{ item.title }}</span>
                <span class="d-block small text-body-secondary">{{ item.category }} • {{ item.subtitle }}</span>
              </span>
            </button>
          </li>
        </ul>
      </div>
    </div>
  </dialog>
</template>
