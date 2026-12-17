<script setup lang="ts">
import { computed } from 'vue'
import UiAnimatedNumber from '../../shared/components/UiAnimatedNumber.vue'
const props = defineProps<{ percent: number; setup: boolean; failed: boolean; light: boolean }>()
const orbitNodes = computed(() =>
  [0, 8, 20, 42, 64, 76, 85, 92, 100].map((value, i) => {
    const a = ((i * 40 - 90) * Math.PI) / 180
    return {
      x: 320 + Math.cos(a) * 202,
      y: 320 + Math.sin(a) * 202,
      active: props.setup && props.percent >= value,
    }
  }),
)
</script>
<template>
  <div class="orbital" :class="{ failed, light, complete: percent === 100 }">
    <svg viewBox="0 0 640 640" fill="none" aria-hidden="true">
      <defs>
        <linearGradient id="or-path" x1="0" y1="0" x2="1" y2=".35">
          <stop :stop-color="light ? '#367ddd' : '#97faff'" />
          <stop offset=".32" stop-color="#5d9bff" stop-opacity=".25" />
          <stop offset=".68" stop-color="#997aff" stop-opacity=".2" />
          <stop offset="1" :stop-color="light ? '#774fcb' : '#c09aff'" />
        </linearGradient>
        <linearGradient id="or-energy" x1=".1" y1="0" x2=".75" y2="1">
          <stop :stop-color="light ? '#008bc8' : '#a6f5ff'" />
          <stop offset=".43" :stop-color="light ? '#385fee' : '#4fceff'" />
          <stop offset=".9" :stop-color="light ? '#6c40d4' : '#8270ff'" />
        </linearGradient>
        <radialGradient id="or-core" fx=".22" fy=".12">
          <stop :stop-color="light ? '#ffffff' : '#28498a'" />
          <stop offset=".65" :stop-color="light ? '#effaff' : '#102958'" />
          <stop offset="1" :stop-color="light ? '#d4e5ff' : '#080f31'" />
        </radialGradient>
        <radialGradient id="or-halo">
          <stop stop-color="#205afd" stop-opacity=".75" />
          <stop offset=".54" stop-color="#316fff" stop-opacity=".25" />
          <stop offset="1" stop-color="#1040c9" stop-opacity="0" />
        </radialGradient>
        <radialGradient id="or-star">
          <stop stop-color="#fff" />
          <stop offset=".16" stop-color="#b6ffff" />
          <stop offset=".32" stop-color="#67dfff" stop-opacity=".82" />
          <stop offset="1" stop-color="#4da7ff" stop-opacity="0" />
        </radialGradient>
        <filter id="or-blur" x="-80%" y="-80%" width="260%" height="260%">
          <feGaussianBlur stdDeviation="5" />
        </filter>
      </defs>
      <circle cx="320" cy="320" r="320" fill="url(#or-halo)" />
      <g stroke="#6daaff">
        <circle cx="320" cy="320" r="255" stroke-opacity=".2" stroke-dasharray="1 7" />
        <circle cx="320" cy="320" r="235" stroke-opacity=".12" />
        <circle cx="320" cy="320" r="202" stroke-opacity=".38" />
        <circle v-for="i in 6" :key="i" cx="320" cy="320" :r="114 + i * 10" stroke-opacity=".17" />
        <path
          d="M15 320h90m430 0h90M320 15v90m0 430v90"
          stroke-opacity=".34"
          stroke-dasharray="2 5"
        />
      </g>
      <g class="outer-spin spin">
        <g v-for="i in 4" :key="i" :transform="'rotate(' + i * 90 + ' 320 320)'">
          <path d="M320 85a235 235 0 0 1 86 16" stroke="url(#or-path)" stroke-width="2" />
          <path d="M320 75v19m-4-15h8" stroke="#9ee3ff" />
        </g>
        <circle
          cx="320"
          cy="320"
          r="219"
          stroke="#85beff"
          stroke-dasharray="1 18.11"
          stroke-width="5"
          opacity=".5"
        />
      </g>
      <g v-for="(tilt, i) in [-27, 32]" :key="tilt" :transform="'rotate(' + tilt + ' 320 320)'">
        <ellipse
          cx="320"
          cy="320"
          :rx="309 - i * 18"
          :ry="116 + i * 12"
          stroke="url(#or-path)"
          stroke-width="1.2"
        />
        <ellipse
          cx="320"
          cy="320"
          :rx="318 - i * 18"
          :ry="123 + i * 12"
          stroke="#8ad5ff"
          stroke-opacity=".32"
          stroke-dasharray="1 7"
        />
        <g :transform="'translate(320 320) scale(1 ' + (116 + i * 12) / (309 - i * 18) + ')'">
          <g class="satellite" :class="{ second: i }">
            <g
              :transform="
                'translate(' +
                (309 - i * 18) +
                ' 0) scale(1 ' +
                (309 - i * 18) / (116 + i * 12) +
                ')'
              "
            >
              <circle r="26" fill="url(#or-star)" />
              <circle r="6" fill="white" />
              <path d="M-31 0h62M0 -25V25" stroke="#afffff" opacity=".7" />
            </g>
          </g>
        </g>
      </g>
      <g v-for="(n, i) in orbitNodes" :key="i" :transform="'translate(' + n.x + ' ' + n.y + ')'">
        <circle v-if="n.active" class="ignition" r="20" fill="url(#or-star)" />
        <circle r="5" :fill="n.active ? 'white' : light ? '#628de1' : '#12254d'" stroke="#91c6ff" />
      </g>
      <circle cx="320" cy="320" r="146" :fill="light ? '#f5fbff' : '#0d1840'" stroke="#486bbc" />
      <circle
        cx="320"
        cy="320"
        r="129"
        fill="url(#or-core)"
        stroke="url(#or-path)"
        stroke-width="1.5"
      />
      <circle
        cx="320"
        cy="320"
        r="140"
        :stroke="light ? '#4372d6' : '#89d8ff'"
        stroke-width="6"
        stroke-opacity=".38"
        stroke-dasharray="1 5.11"
      />
      <g class="spin">
        <circle
          cx="320"
          cy="320"
          r="167"
          stroke="url(#or-energy)"
          stroke-opacity=".8"
          stroke-dasharray="110 12 3 9 72 320"
          stroke-width="2"
        />
      </g>
      <g transform="rotate(-90 320 320)">
        <circle
          v-for="b in [true, false]"
          :key="String(b)"
          cx="320"
          cy="320"
          r="152"
          pathLength="100"
          class="progress"
          :filter="b ? 'url(#or-blur)' : undefined"
          :stroke="failed ? '#ff916e' : 'url(#or-energy)'"
          :stroke-width="b ? 11 : 4"
          stroke-linecap="round"
          :stroke-dasharray="(setup ? percent : 78) + ' 100'"
        />
      </g>
      <g v-if="!setup" transform="translate(252 245) scale(3.8)" class="emblem">
        <path d="M18 1 34 10 18 19 2 10Z" fill="#9cdfff" />
        <path d="m2 10 16 9v18L2 28Z" fill="#3478fc" />
        <path d="M18 19 34 10v7L18 26Zm0 11 16-9v7l-16 9Z" fill="#718dff" />
        <path d="m10 14.5 16-9 4.2 2.4-16 9z" fill="#fff" />
        <path d="m10 14.5 4.2 2.4v8.5L10 23Z" fill="#dce8ff" />
      </g>
    </svg>
    <div v-if="setup" class="readout">
      <span>
        <UiAnimatedNumber :value="percent" :duration="650" />
        <small>%</small>
      </span>
      <b>
        {{
          failed ? 'ATTENTION' : percent === 100 ? 'ONLINE' : percent ? 'INITIALIZING' : 'STANDBY'
        }}
      </b>
    </div>
  </div>
</template>
<style scoped>
.orbital {
  position: relative;
  width: min(46vw, 71dvh, 650px);
  aspect-ratio: 1;
  container-type: inline-size;
}
svg {
  display: block;
  width: 100%;
  height: 100%;
  overflow: visible;
}
.readout {
  position: absolute;
  inset: 0;
  display: grid;
  align-content: center;
  justify-items: center;
  gap: 1.5cqw;
  color: #fff;
  text-shadow: 0 0 32px #4da8ff7d;
}
.readout > span {
  font-size: 11.5cqw;
  font-weight: 640;
  letter-spacing: -0.07em;
  line-height: 1.1;
}
.readout small {
  font-size: 5cqw;
  color: #a3e5ff;
  margin-left: 0.12em;
}
.readout b {
  font:
    600 2.2cqw/1.2 'Cascadia Mono',
    Consolas,
    monospace;
  letter-spacing: 0.18em;
  color: #99dffe;
}
.failed b {
  color: #ffc49c;
}
.complete b {
  color: #7fffe9;
}
.light .readout {
  color: #162f76;
  text-shadow: 0 2px 8px #ffffff;
}
.light small,
.light b {
  color: #3159ac;
}
.light.complete b {
  color: #007362;
}
.light.failed b {
  color: #ad3b24;
}
@media (prefers-reduced-motion: no-preference) {
  .spin,
  .satellite {
    animation: revolve 41s linear 80 both;
    transform-origin: 320px 320px;
  }
  .outer-spin {
    animation-duration: 89s;
    animation-direction: reverse;
  }
  .satellite {
    animation-duration: 19s;
    animation-delay: -7s;
    transform-origin: 0 0;
  }
  .satellite.second {
    animation-duration: 26s;
    animation-delay: -21s;
    animation-direction: reverse;
  }
  .emblem {
    animation: light 4s ease-in-out 60 alternate both;
  }
  .progress {
    transition: stroke-dasharray 0.65s ease-in-out;
  }
  .ignition {
    animation: ignition 0.76s ease-out;
  }
}
@keyframes ignition {
  from {
    opacity: 0;
    transform: scale(0.4);
  }
  42% {
    opacity: 1;
    transform: scale(1.7);
  }
}
@keyframes revolve {
  to {
    transform: rotate(360deg);
  }
}
@keyframes light {
  from {
    filter: drop-shadow(0 0 2px #3385fa);
  }
  to {
    filter: drop-shadow(0 0 6px #5bbdff);
  }
}
@media (max-width: 850px) {
  .orbital {
    width: min(65vw, 28dvh, 330px);
    margin: -18px 0;
  }
}
</style>
