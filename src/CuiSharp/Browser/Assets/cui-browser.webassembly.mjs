// .NET WebAssembly adapter for the shared page: the runtime has no heap handle for JavaScript,
// so every C# bridge passes an address into the module's linear memory and we lend the shared
// page a typed-array view for the synchronous call.
import * as page from './cui-page.mjs';

// Cache the module, not its HEAPU8 view: the view can be replaced when linear memory grows.
let moduleCache;
const heap = () => (moduleCache ??= globalThis.getDotnetRuntime(0).Module).HEAPU8;
const bytes = (buffer, ptr, length) => new Uint8Array(buffer, ptr, length);

export function present(ptr, width, height, x, y, dirtyWidth, dirtyHeight) {
  page.present(bytes(heap().buffer, ptr, width * height * 4), width, height, x, y, dirtyWidth, dirtyHeight);
}

export function presentGpu(
  vertexPtr, vertexBytes, indexPtr, indexBytes, commandPtr, commandBytes,
  width, height, count, clearColor, atlas) {
  const buffer = heap().buffer;
  page.presentGpu(
    bytes(buffer, vertexPtr, vertexBytes),
    bytes(buffer, indexPtr, indexBytes),
    bytes(buffer, commandPtr, commandBytes),
    width, height, count, clearColor, atlas);
}

export const textures = {
  create(w, h, fmt, ptr, byteLength) {
    return page.textures.create(w, h, fmt, ptr ? bytes(heap().buffer, ptr, byteLength) : null);
  },
  update(t, x, y, w, h, ptr, stride, byteLength) {
    page.textures.update(t, x, y, w, h, bytes(heap().buffer, ptr, byteLength), stride);
  },
  destroy(t) { page.textures.destroy(t); },
};

export const emoji = {
  draw(ptr, utf8Length, px, outPtr) {
    const buffer = heap().buffer;
    return page.emoji.draw(bytes(buffer, ptr, utf8Length), px, bytes(buffer, outPtr, px * px * 4));
  },
};

export const clipboard = page.clipboard;
export const background = page.background;
export const ime = page.ime;
export function fail(message) { page.fail(message); }
