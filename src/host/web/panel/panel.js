import { open } from './interface.js';
const program = await WebAssembly.compileStreaming(fetch(new URL('panel.wasm', import.meta.url)));
export const page = await open(program, document.body, { file: '', text: '' });
