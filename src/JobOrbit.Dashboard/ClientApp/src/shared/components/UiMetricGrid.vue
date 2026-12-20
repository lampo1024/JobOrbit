<template>
  <section class="es-panel metric-grid">
    <div><slot /></div>
  </section>
</template>
<style scoped>
.metric-grid {
  container: metrics / inline-size;
}
.metric-grid > div {
  display: grid;
  /* 同组指标共用一个边框，分隔线占据栅格间隙，窄屏换行时也不叠加描边。 */
  gap: 1px;
  background: var(--line);
  border-radius: inherit;
  overflow: hidden;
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
  }
  .metric-grid > div:has(> :nth-child(3):last-child) > :first-child {
    grid-column: 1/-1;
  }
}
/* 表格上方的指标在小屏改成紧凑排版，运行概览仍保留完整卡片。 */
@media (max-height: 760px), (max-width: 1100px) {
  .es-fill-page > .metric-grid :deep(.metric) {
    padding: 8px 12px;
  }
  .es-fill-page > .metric-grid :deep(.metric .hint) {
    display: none;
  }
  .es-fill-page > .metric-grid :deep(.metric strong) {
    font-size: 16px;
    line-height: 22px;
    margin-top: 0;
  }
  @container metrics (min-width: 530px) {
    .es-fill-page > .metric-grid > div,
    .es-fill-page > .metric-grid > div:has(> :nth-child(3):last-child) {
      grid-auto-flow: column;
      grid-template-columns: none;
    }
    .es-fill-page > .metric-grid > div:has(> :nth-child(3):last-child) > :first-child {
      grid-column: auto;
    }
  }
}
@media (max-height: 540px) {
  .es-fill-page > .metric-grid :deep(.metric) {
    padding: 5px 8px;
  }
  .es-fill-page > .metric-grid :deep(.copy) {
    display: flex;
    gap: 5px;
    align-items: center;
    white-space: nowrap;
  }
  .es-fill-page > .metric-grid :deep(.metric strong) {
    font-size: 13px;
    overflow: hidden;
    text-overflow: ellipsis;
  }
}
</style>
