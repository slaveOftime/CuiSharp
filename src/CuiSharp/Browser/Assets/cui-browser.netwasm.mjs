// NetWasm adapter for the shared page: a Span<byte> parameter already arrives as a typed-array
// view over guest memory, so the shared page is the service module directly.
export { textures, present, presentGpu, emoji, clipboard, background, ime, fail } from './cui-page.mjs';
