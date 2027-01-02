import { define } from './element.js';
const at = name => new URL(name, import.meta.url);
export const EditorElement = define('puck-editor', at('editor.wasm'), at('editor.css'), { }, { file: '', text: '' }, ['show', 'file', 'missing', 'texts', 'gathered', 'files', 'up', 'down', 'server', 'changed', 'renamed', 'gone', 'settings', 'go', 'reading', 'focus', 'picker', 'command']);
