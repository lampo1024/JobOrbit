<template>
  <span class="running-indicator" aria-hidden="true">
    <i />
    <i />
    <i />
    <i />
  </span>
</template>
<style scoped>
/* 动画只变换条形高度，不参与布局。移除状态标记时浏览器自动结束动画。 */
.running-indicator {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: space-between;
  width: 1.08em;
  height: 1em;
  color: inherit;
  vertical-align: middle;
}
.running-indicator i {
  display: block;
  width: 16%;
  height: 100%;
  background: currentColor;
  border-radius: 1em;
}
.running-indicator i:nth-child(1) {
  transform: scaleY(0.42);
  animation-delay: -0.64s;
}
.running-indicator i:nth-child(2) {
  transform: scaleY(0.9);
  animation-delay: -0.22s;
}
.running-indicator i:nth-child(3) {
  transform: scaleY(0.57);
  animation-delay: -0.5s;
}
.running-indicator i:nth-child(4) {
  transform: scaleY(0.75);
  animation-delay: -0.08s;
}
@media (prefers-reduced-motion: no-preference) {
  .running-indicator i {
    animation: running-bars 1s ease-in-out infinite;
  }
}
@keyframes running-bars {
  0%,
  100% {
    transform: scaleY(0.28);
  }
  42% {
    transform: scaleY(1);
  }
  72% {
    transform: scaleY(0.48);
  }
}
</style>
