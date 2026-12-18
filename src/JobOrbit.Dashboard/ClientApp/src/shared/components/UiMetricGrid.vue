<template>
  <section class="metric-grid">
    <div><slot /></div>
  </section>
</template>
<style scoped>
.metric-grid {
  container: metrics / inline-size;
}
.metric-grid > div {
  display: grid;
  gap: var(--gap);
  grid-auto-flow: column;
  grid-auto-columns: minmax(0, 1fr);
}

.metric-grid > div:has(> :nth-child(3):last-child) {
  grid-template-columns: minmax(0, 1.5fr) repeat(2, minmax(0, 1fr));
}
/* 按实际内容宽度适配，侧栏折叠后可自动切回四列。 */
@container metrics (max-width:795px) {
  .metric-grid > div,
  .metric-grid > div:has(> :nth-child(3):last-child) {
    grid-auto-flow: row;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    gap: 10px;
  }
  .metric-grid > div:has(> :nth-child(3):last-child) > :first-child {
    grid-column: 1/-1;
  }
}
</style>
