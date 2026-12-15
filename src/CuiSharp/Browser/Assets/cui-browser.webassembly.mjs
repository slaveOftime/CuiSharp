// .NET WebAssembly adapter for the shared page: the runtime has no heap handle for JavaScript,
// so every C# bridge passes an address into the module's linear memory and we lend the shared
// page a typed-array view for the synchronous call.
import * as page from './cui-page.mjs';

const heap = () => globalThis.getDotnetRuntime(0).Module.HEAPU8;
const heapBytes = (ptr, length) => new Uint8Array(heap().buffer, ptr, length);

export function present(ptr, width, height, x, y, dirtyWidth, dirtyHeight) {
  page.present(heapBytes(ptr, width * height * 4), width, height, x, y, dirtyWidth, dirtyHeight);
}

export function presentGpu(
  vertexPtr, vertexBytes, indexPtr, indexBytes, commandPtr, commandBytes,
  width, height, count, clearColor, atlas) {
  page.presentGpu(
    heapBytes(vertexPtr, vertexBytes),
    heapBytes(indexPtr, indexBytes),
    heapBytes(commandPtr, commandBytes),
    width, height, count, clearColor, atlas);
}

export const textures = {
  create(w, h, fmt, ptr, byteLength) {
    return page.textures.create(w, h, fmt, ptr ? heapBytes(ptr, byteLength) : null);
  },
  update(t, x, y, w, h, ptr, stride, byteLength) {
    page.textures.update(t, x, y, w, h, heapBytes(ptr, byteLength), stride);
  },
  destroy(t) { page.textures.destroy(t); },
};

export const emoji = {
  draw(ptr, utf8Length, px, outPtr) {
    return page.emoji.draw(heapBytes(ptr, utf8Length), px, heapBytes(outPtr, px * px * 4));
  },
};

export const ime = page.ime;
export function fail(message) { page.fail(message); }
