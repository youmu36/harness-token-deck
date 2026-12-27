<script setup lang="ts">
defineProps<{name:string;size?:number}>()
const paths:Record<string,string>={
 cloud:'M7 18H6a4.5 4.5 0 0 1-.6-9A7 7 0 0 1 19 10a4 4 0 0 1-1 8h-1 M9 15l3-3 3 3 M12 12v9',ledger:'M3 5h18v15H3z M3 10h18 M9 10v10 M6 7.5h1',price:'M4 3h9l8 8-10 10-8-8V4z M8 8h.1 M8 7a1 1 0 1 0 .1 0',wallet:'M3 7h17v13H3z M3 7V5l13-2v4 M21 12h-6v4h6z',stats:'M4 20V9m5 11V4m6 16v-8m5 8V6',settings:'M4 6h16M4 12h16M4 18h16M9 4v4m7 2v4m-9 2v4',
 sun:'M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1 1m12 12 1 1M5 19l1-1M18 6l1-1M17 12a5 5 0 1 1-10 0 5 5 0 1 1 10 0',moon:'M20 15a9 9 0 0 1-11-11A9 9 0 1 0 20 15z',
 refresh:'M4 5v6h6M5 10a8 8 0 1 1 1 7',down:'M5 12l7 7 7-7M12 5v14',up:'M5 12l7-7 7 7M12 19V5',cache:'M4 7l8-4 8 4-8 4zM4 12l8 4 8-4M4 17l8 4 8-4',rate:'M5 19 19 5M9 7a2 2 0 1 1-4 0 2 2 0 1 1 4 0M19 17a2 2 0 1 1-4 0 2 2 0 1 1 4 0',sum:'M19 5H5l8 7-8 7h14',coin:'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M15 8h-4a2 2 0 0 0 0 4h2a2 2 0 0 1 0 4H9m3-10v12',plus:'M5 12h14M12 5v14',arrow:'M5 12h14M13 6l6 6-6 6',clock:'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0M12 7v5l3 2',close:'M6 6l12 12M6 18 18 6',folder:'M3 5h7l2 3h9v12H3z',activity:'M2 12h5l3-8 4 16 3-8h5',calc:'M5 3h14v18H5zM8 7h8M9 11h.1M15 11h.1M9 16h.1M15 16h.1',back:'M19 12H5m6-6-6 6 6 6',check:'M4 12l5 5L20 6'
}
</script>
<template><svg :width="size||18" :height="size||18" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path :d="paths[name]"/></svg></template>
