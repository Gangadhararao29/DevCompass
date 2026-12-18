<script setup lang="ts">
import { RouterView } from 'vue-router';
import AppNavbar from './components/AppNavbar.vue';
</script>

<template>
  <a href="#main-content" class="visually-hidden-focusable position-absolute top-0 start-0 m-2 btn btn-primary btn-sm">
    Skip to main content
  </a>
  <AppNavbar />
  <main id="main-content" tabindex="-1">
    <RouterView />
  </main>
</template>
