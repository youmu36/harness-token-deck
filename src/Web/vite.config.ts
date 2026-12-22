import {readFileSync} from 'node:fs'
import {defineConfig} from 'vite'
import vue from '@vitejs/plugin-vue'
const version=readFileSync(new URL('../../VERSION',import.meta.url),'utf8').trim()
export default defineConfig({plugins:[vue()],base:'./',define:{'import.meta.env.VITE_APP_VERSION':JSON.stringify(version)}})
