<script lang="ts">
import { defineAsyncComponent, ref } from 'vue'
import { call, state, save } from './store'
import SourceSettings, { busy } from './SourceSettings.vue'
const result = ref('')
</script>
<script setup lang="ts">
const Guide = defineAsyncComponent(() => import('./Guide.vue'))
const guide = ref(false),
  version = import.meta.env.VITE_APP_VERSION
function pref(key: string, value: boolean | number) {
  return save('settings', { ...state.settings, [key]: value })
}
const options = {
  dark: '深色模式',
  countdown: '显示倒计时',
  tray: '关闭至托盘',
  startup: '登录后启动至托盘'
} as const
</script>
<template>
  <section class="panel stack">
    <div class="spread wrap">
      <h2>显示与后台运行</h2>
      <div class="row">
        <small>Harness Token Deck · v{{ version }}</small
        ><button aria-haspopup="dialog" @click="guide = true">使用指南</button>
      </div>
    </div>
    <div class="row wrap">
      <label class="check" v-for="(v, k) in options"
        ><input type="checkbox" :checked="state.settings[k]" @change="pref(k, !state.settings[k])" />{{ v }}</label
      >
    </div>
    <div class="row wrap">
      <label
        >账务时区 · 仅对之后生效<select
          :value="state.settings.offset"
          @change="pref('offset', Number(($event.target as HTMLSelectElement).value))"
        >
          <option v-for="i in 105" :value="(i - 49) * 15">UTC {{ i >= 49 ? '+' : '' }}{{ (i - 49) / 4 }}</option>
        </select></label
      ><label
        >活跃余额间隔偏好<select
          :value="state.settings.interval"
          @change="pref('interval', Number(($event.target as HTMLSelectElement).value))"
        >
          <option v-for="i in 5" :value="i">{{ i }} 分钟</option>
        </select></label
      ><small>空闲时每 5 分钟查询已绑定账户</small>
    </div>
  </section>
  <SourceSettings />
  <section class="panel stack">
    <h2>数据管理</h2>
    <span class="muted">数据库　{{ state.home }}\deck.sqlite</span>
    <div class="row wrap">
      <button :disabled="busy" @click="call('moveDatabase')">迁移数据库文件夹</button
      ><button @click="call<string>('backup').then((r) => (result = r))">创建备份</button
      ><button @click="call<string>('restore').then((r) => (result = r))">恢复至独立目录</button>
    </div>
    <small>备份包含本地路径和账户账目，请妥善保管。恢复后须复核来源、授权及设备共享范围。</small>
    <p v-if="result">{{ result }}</p>
  </section>
  <section class="panel spread wrap">
    <div>
      <h2>卸载软件</h2>
      <small v-if="!state.canUninstall">当前目录没有安装清单或卸载程序。本地试用版可在退出后移除程序目录。</small>
      <small v-else-if="state.customHome">当前使用独立数据目录。卸载仅移除程序，保留所有数据。</small>
      <small v-else>退出后打开卸载向导。默认保留数据，也可选择删除当前账本和本机设置。</small>
    </div>
    <button :disabled="busy || !state.canUninstall" @click="call('uninstall')">卸载 Harness Token Deck</button>
  </section>
  <Guide v-if="guide" @close="guide = false" />
</template>
