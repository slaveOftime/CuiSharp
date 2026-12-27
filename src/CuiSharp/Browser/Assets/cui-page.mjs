// The browser page shared by every CuiSharp web target.
//
// The C# host owns the frame; this module owns the canvas, input, IME proxy, font fallbacks,
// WebGL2 renderer and software framebuffer presentation. The flavor adapter in cui-browser.mjs
// converts between this module's typed-array views and the runtime's JS interop boundary.

const VS = `#version 300 es
precision highp float; precision highp int;
in vec2 a_pos; in vec2 a_uv; in vec2 a_local; in vec2 a_half; in vec4 a_radii; in vec2 a_params; in vec4 a_color; in vec4 a_bcolor;
uniform vec2 u_viewport;
out vec2 v_uv; out vec2 v_local; flat out vec2 v_half; flat out vec4 v_radii; flat out vec2 v_params; out vec4 v_color; flat out vec4 v_bcolor;
void main() {
  v_uv = a_uv; v_local = a_local; v_half = a_half; v_radii = a_radii;
  v_params = a_params; v_color = a_color; v_bcolor = a_bcolor;
  gl_Position = vec4(a_pos.x / u_viewport.x * 2.0 - 1.0, 1.0 - a_pos.y / u_viewport.y * 2.0, 0.0, 1.0);
}`;

const FS = `#version 300 es
precision highp float; precision highp int;
in vec2 v_uv; in vec2 v_local; flat in vec2 v_half; flat in vec4 v_radii; flat in vec2 v_params; in vec4 v_color; flat in vec4 v_bcolor;
uniform sampler2D u_tex;
out vec4 frag;
float sd_rrect(vec2 p, vec2 b, vec4 r) {
  float rr = p.x < 0.0 ? (p.y < 0.0 ? r.x : r.w) : (p.y < 0.0 ? r.y : r.z);
  rr = min(rr, min(b.x, b.y));
  vec2 q = abs(p) - b + rr;
  return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - rr;
}
float erf_(float x) {
  float s = sign(x); x = abs(x);
  float t = 1.0 / (1.0 + 0.3275911 * x);
  float y = 1.0 - (((((1.061405429 * t - 1.453152027) * t) + 1.421413741) * t - 0.284496736) * t + 0.254829592) * t * exp(-x * x);
  return s * y;
}
void main() {
  int mode = int(v_params.y + 0.5);
  vec4 c = v_color;
  if (mode == 4) { frag = vec4(c.rgb * c.a, c.a); return; }
  if (mode == 0) { float a = c.a * texture(u_tex, v_uv).r; frag = vec4(c.rgb * a, a); return; }
  float d = sd_rrect(v_local, v_half, v_radii);
  if (mode == 1) {
    float outer = clamp(0.5 - d, 0.0, 1.0);
    float bw = v_params.x;
    float inner = bw > 0.0 ? clamp(0.5 - (d + bw), 0.0, 1.0) : outer;
    float fa = c.a * inner, ba = v_bcolor.a * (outer - inner);
    frag = vec4(c.rgb * fa + v_bcolor.rgb * ba, fa + ba);
  } else if (mode == 2) {
    float s = max(v_params.x, 0.01);
    float a = c.a * 0.5 * (1.0 - erf_(d / (s * 1.41421356)));
    frag = vec4(c.rgb * a, a);
  } else {
    float cov = clamp(0.5 - d, 0.0, 1.0);
    vec4 t = texture(u_tex, v_uv);
    float k = c.a * cov;
    frag = vec4(t.rgb * t.a * c.rgb * k, t.a * k);
  }
}`;

const VERTEX_SIZE = 64;   // sizeof(cui_vertex)
const CMD_SIZE = 28;      // sizeof(cui_draw_cmd) on wasm32: 4-byte pointers

class GLRenderer {
  constructor(canvas, keepDrawingBuffer) {
    const gl = canvas.getContext('webgl2', {
      alpha: false, antialias: false, depth: false, stencil: false,
      premultipliedAlpha: true, preserveDrawingBuffer: keepDrawingBuffer,
    });
    if (!gl) throw new Error('WebGL2 is not available');
    this.gl = gl;
    this.textures = new Map();
    this.nextTex = 1;
    this.commandBuffer = null;
    this.commandOffset = 0;
    this.commandByteLength = 0;
    this.commandView = null;
    const sh = (type, src) => {
      const s = gl.createShader(type);
      gl.shaderSource(s, src); gl.compileShader(s);
      if (!gl.getShaderParameter(s, gl.COMPILE_STATUS)) throw new Error('CUI shader: ' + gl.getShaderInfoLog(s));
      return s;
    };
    const p = gl.createProgram();
    const vs = sh(gl.VERTEX_SHADER, VS), fs = sh(gl.FRAGMENT_SHADER, FS);
    gl.attachShader(p, vs);
    gl.attachShader(p, fs);
    ['a_pos', 'a_uv', 'a_local', 'a_half', 'a_radii', 'a_params', 'a_color', 'a_bcolor'].forEach((n, i) => gl.bindAttribLocation(p, i, n));
    gl.linkProgram(p);
    if (!gl.getProgramParameter(p, gl.LINK_STATUS)) throw new Error('CUI program: ' + gl.getProgramInfoLog(p));
    gl.deleteShader(vs);
    gl.deleteShader(fs);
    this.program = p;
    this.uViewport = gl.getUniformLocation(p, 'u_viewport');
    this.uTex = gl.getUniformLocation(p, 'u_tex');
    this.vao = gl.createVertexArray();
    this.vbo = gl.createBuffer();
    this.ebo = gl.createBuffer();
    gl.bindVertexArray(this.vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.vbo);
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, this.ebo);
    const attr = (i, n, type, norm, off) => { gl.enableVertexAttribArray(i); gl.vertexAttribPointer(i, n, type, norm, VERTEX_SIZE, off); };
    attr(0, 2, gl.FLOAT, false, 0);    // x, y
    attr(1, 2, gl.FLOAT, false, 8);    // u, v
    attr(2, 2, gl.FLOAT, false, 16);   // lx, ly
    attr(3, 2, gl.FLOAT, false, 24);   // hw, hh
    attr(4, 4, gl.FLOAT, false, 32);   // radii
    attr(5, 2, gl.FLOAT, false, 48);   // border, mode
    attr(6, 4, gl.UNSIGNED_BYTE, true, 56);   // color
    attr(7, 4, gl.UNSIGNED_BYTE, true, 60);   // border color
    gl.bindVertexArray(null);
  }

  // px is a view over the guest's pixels, empty for a texture CUI fills in later.
  createTexture(w, h, fmt, px) {
    const gl = this.gl, t = gl.createTexture();
    gl.bindTexture(gl.TEXTURE_2D, t);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
    gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 0);
    const pixels = px && px.length ? px : null;
    if (fmt === 1) gl.texImage2D(gl.TEXTURE_2D, 0, gl.R8, w, h, 0, gl.RED, gl.UNSIGNED_BYTE, pixels);
    else gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, w, h, 0, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
    const id = this.nextTex++;
    this.textures.set(id, { t, fmt });
    return id;
  }

  updateTexture(id, x, y, w, h, px, stride) {
    const gl = this.gl, e = this.textures.get(id);
    if (!e) return;
    gl.bindTexture(gl.TEXTURE_2D, e.t);
    gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
    gl.pixelStorei(gl.UNPACK_ROW_LENGTH, stride / e.fmt);
    gl.texSubImage2D(gl.TEXTURE_2D, 0, x, y, w, h, e.fmt === 1 ? gl.RED : gl.RGBA, gl.UNSIGNED_BYTE, px);
    gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 0);
  }

  destroyTexture(id) {
    const e = this.textures.get(id);
    if (e) { this.gl.deleteTexture(e.t); this.textures.delete(id); }
  }

  // Draws one frame: the vertices and indices as views, the command list parsed with a cached DataView.
  draw(vertices, indices, commands, W, H, count, clearColor, atlas, canvas) {
    const gl = this.gl;
    if (canvas.width !== W || canvas.height !== H) { canvas.width = W; canvas.height = H; }
    gl.viewport(0, 0, W, H);
    gl.clearColor((clearColor & 255) / 255, ((clearColor >> 8) & 255) / 255, ((clearColor >> 16) & 255) / 255, 1);
    gl.clear(gl.COLOR_BUFFER_BIT);
    if (!indices.length) return;
    gl.enable(gl.BLEND);
    gl.blendEquation(gl.FUNC_ADD);
    gl.blendFunc(gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
    gl.disable(gl.DEPTH_TEST);
    gl.disable(gl.CULL_FACE);
    gl.enable(gl.SCISSOR_TEST);
    gl.useProgram(this.program);
    gl.uniform2f(this.uViewport, W, H);
    gl.uniform1i(this.uTex, 0);
    gl.activeTexture(gl.TEXTURE0);
    gl.bindVertexArray(this.vao);
    gl.bindBuffer(gl.ARRAY_BUFFER, this.vbo);
    gl.bufferData(gl.ARRAY_BUFFER, vertices, gl.STREAM_DRAW);
    gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, this.ebo);
    gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, indices, gl.STREAM_DRAW);
    if (this.commandBuffer !== commands.buffer ||
        this.commandOffset !== commands.byteOffset ||
        this.commandByteLength !== commands.byteLength) {
      this.commandBuffer = commands.buffer;
      this.commandOffset = commands.byteOffset;
      this.commandByteLength = commands.byteLength;
      this.commandView = new DataView(commands.buffer, commands.byteOffset, commands.byteLength);
    }
    const c = this.commandView;
    let bound = -1;
    for (let i = 0; i < count; i++) {
      const base = i * CMD_SIZE;
      const indexCount = c.getUint32(base + 24, true);
      if (!indexCount) continue;
      const cx = c.getFloat32(base, true), cy = c.getFloat32(base + 4, true);
      const cw = c.getFloat32(base + 8, true), ch = c.getFloat32(base + 12, true);
      const x0 = Math.floor(cx), y0 = Math.floor(cy), x1 = Math.ceil(cx + cw), y1 = Math.ceil(cy + ch);
      if (x1 <= x0 || y1 <= y0) continue;
      gl.scissor(x0, H - y1, x1 - x0, y1 - y0);
      const tid = c.getUint32(base + 16, true) || atlas;
      if (tid !== bound) { const e = this.textures.get(tid); gl.bindTexture(gl.TEXTURE_2D, e ? e.t : null); bound = tid; }
      gl.drawElements(gl.TRIANGLES, indexCount, gl.UNSIGNED_INT, c.getUint32(base + 20, true) * 4);
    }
    gl.disable(gl.SCISSOR_TEST);
    gl.bindVertexArray(null);
  }

  dispose() {
    const gl = this.gl;
    for (const e of this.textures.values()) gl.deleteTexture(e.t);
    this.textures.clear();
    gl.deleteBuffer(this.vbo); gl.deleteBuffer(this.ebo);
    gl.deleteVertexArray(this.vao); gl.deleteProgram(this.program);
  }
}

// ---- page -------------------------------------------------------------------

const canvas = document.querySelector('#surface');
const keyboardSink = document.querySelector('#keyboard-sink');
const status = document.querySelector('#status');
let context = null;    // the 2d canvas the software framebuffer is copied into
let gpu = null;        // GLRenderer in gpu mode
let host;
// Read once when the page starts. Callbacks from native code (emoji rasterization, textures)
// must never re-enter C# through a JSExport while CUI is in the middle of a frame.
let settings = {};
let imageData;
let imageWidth = 0;
let imageHeight = 0;
const query = new URLSearchParams(location.search);
const smoke = query.has('smoke');
const measureFrames = query.has('perf');
const wantGpu = query.get('renderer') !== 'software';
// keep the drawing buffer readable between frames: the smoke test and page screenshots
// read pixels from CDP after the frame has composited
const keepBuffer = smoke || query.has('shots');

export const textures = {
  create(w, h, fmt, px) { return gpu ? gpu.createTexture(w, h, fmt, px) : 0; },
  update(t, x, y, w, h, px, stride) { gpu?.updateTexture(t, x, y, w, h, px, stride); },
  destroy(t) { gpu?.destroyTexture(t); },
};
const frameCosts = [];
const frameIntervals = [];
let previousFrameTimestamp = 0;

// CUI has no access to system font files in wasm. Rasterize its emoji requests with
// the browser's system font fallback and copy straight-alpha RGBA into the CUI atlas.
const utf8 = new TextDecoder();
let emojiContext;
function drawEmoji(bytes, px, rgba) {
  // A selection from the picker is inserted by managed code, not by a
  // browser input event. Warm the text fallback as soon as the picker draws.
  loadEmojiFallback();
  emojiContext ??= document.createElement('canvas').getContext('2d', { willReadFrequently: true });
  if (!emojiContext) return false;
  const c = emojiContext;
  if (c.canvas.width !== px || c.canvas.height !== px) c.canvas.width = c.canvas.height = px;
  c.clearRect(0, 0, px, px);
  c.font = `${Math.round(px * 0.84)}px "Apple Color Emoji", "Segoe UI Emoji", "Noto Color Emoji", "Twemoji Mozilla", sans-serif`;
  c.textAlign = 'center';
  c.textBaseline = 'middle';
  c.fillText(utf8.decode(bytes), px / 2, px * 0.54);
  const pixels = c.getImageData(0, 0, px, px).data;
  for (let i = 3; i < pixels.length; i += 4) {
    if (!pixels[i]) continue;
    rgba.set(pixels);
    return true;
  }
  return false;
}

// Browsers anchor composition to a focused DOM editor. CUI reports its caret in
// canvas points (CSS pixels), not bitmap pixels; focus the proxy only while editing.
let caret = null;
let composing = false;
function placeIme() {
  const active = document.activeElement;
  if (!caret) {
    if (active === keyboardSink && !composing) canvas.focus({ preventScroll: true });
    return;
  }
  const rect = canvas.getBoundingClientRect();
  const height = Math.max(1, caret.height);
  Object.assign(keyboardSink.style, {
    left: `${Math.max(0, Math.min(innerWidth - 1, rect.left + caret.x))}px`,
    top: `${Math.max(0, Math.min(innerHeight - height, rect.top + caret.y))}px`,
    height: `${height}px`,
    lineHeight: `${height}px`,
    fontSize: `${Math.max(10, Math.round(height * 0.75))}px`,
  });
  if (active === canvas) keyboardSink.focus({ preventScroll: true });
}

function setCaret(x, y, height, focused) {
  caret = focused ? { x, y, height } : null;
  if (caret) warmCjkFallback();
  placeIme();
}

// Text is drawn by CUI, not CSS. Download a known SFNT face when text entry begins and
// install it between frames; never block startup or defer input to a different field.
let cjkFont;
let emojiFont;
function loadEmojiFallback() {
  return emojiFont ??= loadFallbackFont('emojiFont');
}
function warmCjkFallback() {
  if (settings.cjkFont) cjkFont ??= loadFallbackFont('cjkFont');
}

function typeText(text) {
  if (!text) return;
  if (/[\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}\u3000-\u303f\uff00-\uffef]/u.test(text)) {
    warmCjkFallback();
  }
  if (/[\p{Extended_Pictographic}\p{Emoji_Presentation}]/u.test(text)) loadEmojiFallback();
  host.TypeText(text);
}

async function loadFallbackFont(setting) {
  const asset = settings[setting];
  if (!asset || !host) return false;
  try {
    const response = await fetch(new URL(`./${asset}`, import.meta.url));
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    if (!host.AddFont(new Uint8Array(await response.arrayBuffer()))) throw new Error('invalid font');
    return true;
  } catch (error) {
    console.warn(`Font fallback ${asset} was not installed:`, error);
    return false;
  }
}

// CUI calls the clipboard synchronously during a frame. Keep the copied/pasted text as a
// page-side fallback while the async browser clipboard API writes it for other applications.
let clipboardText = '';
function copyWithSelection(text) {
  const area = document.createElement('textarea');
  area.value = text;
  area.setAttribute('readonly', '');
  area.style.cssText = 'position:fixed;left:-9999px;top:0;opacity:0;pointer-events:none;';
  const active = document.activeElement;
  document.body.append(area);
  area.select();
  try { document.execCommand('copy'); } catch { /* the CUI cache still has the text */ }
  area.remove();
  if (active instanceof HTMLElement && active !== document.body) active.focus({ preventScroll: true });
}
function writeClipboard(text) {
  clipboardText = text;
  if (navigator.clipboard?.writeText) {
    navigator.clipboard.writeText(text).catch(() => copyWithSelection(text));
  } else {
    copyWithSelection(text);
  }
}

function modifiers(event) {
  // Browser CUI is built without __APPLE__, so its primary modifier is Ctrl; Cmd maps to the
  // same primary bit as Ctrl so Mods.Primary shortcuts and text copy/paste work on macOS too.
  return (event.shiftKey ? 1 : 0) | ((event.ctrlKey || event.metaKey) ? 2 : 0)
    | (event.altKey ? 4 : 0);
}

function buttonCode(button) {
  return button === 2 ? 1 : button === 1 ? 2 : 0;
}

function resize() {
  if (!host) return;
  const rect = canvas.getBoundingClientRect();
  const width = Math.max(1, Math.floor(rect.width));
  const height = Math.max(1, Math.floor(rect.height));
  const scale = Math.max(1, window.devicePixelRatio || 1);
  // Rounded, matching CUI's own width_px = vw * scale + 0.5f, so the canvas and the frame
  // CUI lays out agree at fractional display scales such as 1.5.
  const pixelWidth = Math.max(1, Math.round(width * scale));
  const pixelHeight = Math.max(1, Math.round(height * scale));
  if (canvas.width !== pixelWidth || canvas.height !== pixelHeight) {
    canvas.width = pixelWidth;
    canvas.height = pixelHeight;
    imageData = undefined;
  }
  host.Resize(width, height, scale);
  placeIme();   // the canvas moved or resized under the caret
}

// One frame of GL draw data arrives as three views; the page owns the GL objects that read them.
export function presentGpu(vertices, indices, commands, width, height, count, clearColor, atlas) {
  gpu?.draw(vertices, indices, commands, width, height, count, clearColor, atlas, canvas);
}

export function present(rgba, width, height, x, y, dirtyWidth, dirtyHeight) {
  // The ImageData wraps the guest's buffer without a copy and is replaced whenever the
  // view's backing buffer, offset or dimensions change; putImageData then copies just
  // the damage rectangle into the canvas backing store.
  if (!context) return;   // the GL path never calls this
  if (!imageData || imageWidth !== width || imageHeight !== height
      || imageData.data.buffer !== rgba.buffer || imageData.data.byteOffset !== rgba.byteOffset) {
    imageData = new ImageData(new Uint8ClampedArray(rgba.buffer, rgba.byteOffset, width * height * 4), width, height);
    imageWidth = width;
    imageHeight = height;
  }
  context.putImageData(imageData, 0, 0, x, y, dirtyWidth, dirtyHeight);
}

function animationFrame(timestamp) {
  if (!host) return;
  const started = performance.now();
  host.Frame(timestamp);
  if (measureFrames) {
    frameCosts.push(performance.now() - started);
    if (previousFrameTimestamp !== 0) frameIntervals.push(timestamp - previousFrameTimestamp);
    previousFrameTimestamp = timestamp;
    if (frameCosts.length === 180) {
      const costs = [...frameCosts].sort((a, b) => a - b);
      const intervals = [...frameIntervals].sort((a, b) => a - b);
      const mean = frameCosts.reduce((sum, value) => sum + value, 0) / frameCosts.length;
      const p50 = values => values[Math.floor(values.length * 0.50)];
      const p95 = values => values[Math.ceil(values.length * 0.95) - 1];
      console.info(`BROWSER-FRAME-PERF n=${costs.length} mean=${mean.toFixed(2)}ms `
        + `cost-p50=${p50(costs).toFixed(2)}ms cost-p95=${p95(costs).toFixed(2)}ms `
        + `raf-p50=${p50(intervals).toFixed(2)}ms raf-p95=${p95(intervals).toFixed(2)}ms`);
      frameCosts.length = 0;
      frameIntervals.length = 0;
    }
  }
  requestAnimationFrame(animationFrame);
}

function readRegion(x, y, width, height) {
  const scale = canvas.width / canvas.getBoundingClientRect().width;
  const left = Math.round(x * scale);
  const top = Math.round(y * scale);
  const w = Math.round(width * scale);
  const h = Math.round(height * scale);
  if (context) return context.getImageData(left, top, w, h).data;
  const gl = gpu.gl;
  const pixels = new Uint8Array(w * h * 4);
  gl.readPixels(left, canvas.height - top - h, w, h, gl.RGBA, gl.UNSIGNED_BYTE, pixels);
  return pixels;
}

// Check the text ink inside the left end of the field, away from its border and caret.
function hasTextInk(x, y, height) {
  const pixels = readRegion(x + 8, y + 7, 18, height - 14);
  let ink = 0;
  for (let i = 0; i < pixels.length; i += 4) {
    if (pixels[i] < 160 && pixels[i + 1] < 160 && pixels[i + 2] < 160) ink++;
  }
  return ink > 10;
}

async function runSmoke() {
  const frame = () => new Promise(resolve => requestAnimationFrame(resolve));
  const check = (condition, message) => { if (!condition) throw new Error(message); };
  const key = (type, code, options) => keyboardSink.dispatchEvent(new KeyboardEvent(type, { bubbles: true, code, ...options }));
  const input = (inputType, data, isComposing = false) => keyboardSink.dispatchEvent(new InputEvent('beforeinput', {
    bubbles: true, cancelable: true, inputType, data, isComposing,
  }));
  const selectAll = async () => {
    key('keydown', 'ControlLeft', { ctrlKey: true });
    key('keydown', 'KeyA', { ctrlKey: true });
    await frame();
    key('keyup', 'KeyA', { ctrlKey: true });
    key('keyup', 'ControlLeft');
  };
  const paste = text => {
    const data = text === null ? null : new DataTransfer();
    if (data) data.setData('text/plain', text);
    const event = new ClipboardEvent('paste', { bubbles: true, cancelable: true, clipboardData: data });
    if (event.clipboardData !== data) Object.defineProperty(event, 'clipboardData', { value: data });
    keyboardSink.dispatchEvent(event);
  };
  try {
    await frame();
    const inputId = settings['smoke.inputId'];
    if (!inputId) {
      status.textContent = 'BROWSER-SMOKE-OK: frame drawn';
      return;
    }

    const [x, y, width, height] = host.WidgetBounds(`Input ${JSON.stringify(inputId)}`);
    check(width > 0 && height > 0, 'the smoke input field has no layout bounds');
    const rect = canvas.getBoundingClientRect();
    const pointer = { bubbles: true, pointerId: 1, pointerType: 'mouse', button: 0,
      clientX: rect.left + x + width / 2, clientY: rect.top + y + height / 2 };
    canvas.dispatchEvent(new PointerEvent('pointerdown', { ...pointer, buttons: 1 }));
    await frame();
    canvas.dispatchEvent(new PointerEvent('pointerup', pointer));
    await frame();
    const anchor = keyboardSink.getBoundingClientRect();
    check(document.activeElement === keyboardSink && anchor.left >= rect.left + x
      && anchor.left <= rect.left + x + width && anchor.top >= rect.top + y
      && anchor.top < rect.top + y + height, `IME proxy is not anchored inside the name field (${anchor.left}, ${anchor.top})`);
    if (settings.cjkFont) check(cjkFont, 'the CJK fallback did not start loading when the field took focus');

    await selectAll();
    input('insertText', 'Browser Input');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Input', 'ordinary input did not replace the field value');

    // Soft keyboards send Backspace/Delete through beforeinput, often with keyCode 229 on
    // keydown, so the edit has to reach CUI from the input event.
    input('deleteContentBackward', null);
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Inpu',
      'a soft-keyboard Backspace did not delete from the field');
    input('insertText', 't');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Input',
      'the field did not accept text after a soft-keyboard delete');

    // A hardware Backspace reaches CUI from keydown; canceling the DOM default keeps it
    // from being applied twice.
    const backspace = new KeyboardEvent('keydown', {
      bubbles: true, cancelable: true, code: 'Backspace', key: 'Backspace',
    });
    check(!keyboardSink.dispatchEvent(backspace), 'hardware Backspace did not cancel the DOM default');
    await frame();
    key('keyup', 'Backspace');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Inpu',
      'a hardware Backspace did not delete exactly one character');
    input('insertText', 't');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Input',
      'the field did not recover after hardware Backspace');

    // Copy/paste goes through CUI's clipboard hooks and the browser paste event.
    await selectAll();
    key('keydown', 'ControlLeft', { ctrlKey: true });
    key('keydown', 'KeyC', { ctrlKey: true });
    await frame();
    key('keyup', 'KeyC', { ctrlKey: true });
    key('keyup', 'ControlLeft');
    await selectAll();
    input('insertText', 'replaced');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'replaced', 'the field did not accept replacement text');
    await selectAll();
    paste(null);
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Input', 'copy/paste did not round-trip the field value');
    await selectAll();
    input('insertText', 'replaced');
    await frame();
    await selectAll();
    paste('');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'replaced',
      'an empty clipboard pasted stale cached text');
    await selectAll();
    paste('Pasted from the clipboard');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Pasted from the clipboard', 'a system paste did not replace the field value');

    await selectAll();
    input('insertText', 'Browser Input');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Input', 'the field did not return to its IME test value');

    await selectAll();
    keyboardSink.dispatchEvent(new CompositionEvent('compositionstart'));
    input('insertCompositionText', 'zhong', true);
    key('keydown', 'Backspace', { isComposing: true });
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === 'Browser Input', 'IME preedit or its key leaked into the field');
    keyboardSink.dispatchEvent(new CompositionEvent('compositionend', { data: '中文' }));
    if (settings.cjkFont) check(await cjkFont, 'Chinese font fallback did not load');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文', 'IME commit was lost or duplicated');
    check(hasTextInk(x, y, height), 'the committed Chinese text did not paint');

    // Firefox can dispatch a final composition input after compositionend; it is the
    // same commit and must not append the text twice.
    keyboardSink.value = '中文';
    keyboardSink.dispatchEvent(new InputEvent('beforeinput', {
      bubbles: true, cancelable: true, inputType: 'insertCompositionText', data: '中文', isComposing: false,
    }));
    keyboardSink.dispatchEvent(new InputEvent('input', {
      bubbles: true, inputType: 'insertCompositionText', data: '中文', isComposing: false,
    }));
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文',
      'a final input after compositionend duplicated the committed text');

    // Gboard can leave compositionend until the field blurs. Enter must commit the visible
    // preedit immediately, and the late compositionend/input pair must be ignored.
    await selectAll();
    keyboardSink.dispatchEvent(new CompositionEvent('compositionstart'));
    keyboardSink.value = '中文';
    keyboardSink.dispatchEvent(new InputEvent('input', {
      bubbles: true, inputType: 'insertCompositionText', data: '中文', isComposing: true,
    }));
    input('insertLineBreak', null, true);
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文',
      'Enter did not commit an open IME composition');
    keyboardSink.dispatchEvent(new CompositionEvent('compositionend', { data: '中文' }));
    keyboardSink.value = '中文';
    keyboardSink.dispatchEvent(new InputEvent('input', {
      bubbles: true, inputType: 'insertCompositionText', data: '中文', isComposing: false,
    }));
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文',
      'a delayed composition end duplicated text');

    // Some Gboard commits describe the final IME payload as a space while the textarea
    // already holds the chosen characters; the visible text must win.
    await selectAll();
    keyboardSink.dispatchEvent(new CompositionEvent('compositionstart'));
    keyboardSink.value = '中文';
    keyboardSink.dispatchEvent(new InputEvent('input', {
      bubbles: true, inputType: 'insertCompositionText', data: '中文', isComposing: true,
    }));
    keyboardSink.dispatchEvent(new CompositionEvent('compositionend', { data: ' ' }));
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文',
      'an IME commit described as a space lost the visible text');
    input('insertText', '中文');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文中文',
      'a repeated plain candidate insertion was mistaken for a composition echo');

    // If the IME ends the composition after clearing its DOM value, the last visible
    // composition still holds the chosen characters; a trailing space describes it.
    await selectAll();
    keyboardSink.dispatchEvent(new CompositionEvent('compositionstart'));
    keyboardSink.value = '中文';
    keyboardSink.dispatchEvent(new InputEvent('input', {
      bubbles: true, inputType: 'insertCompositionText', data: '中文', isComposing: true,
    }));
    keyboardSink.value = '';
    keyboardSink.dispatchEvent(new CompositionEvent('compositionend', { data: ' ' }));
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文',
      'a whitespace composition end lost the committed preedit text');

    // Gboard also commits a word with punctuation: the preedit must be committed before
    // the punctuation is inserted, not merged into the DOM composition.
    await selectAll();
    keyboardSink.dispatchEvent(new CompositionEvent('compositionstart'));
    keyboardSink.value = '中文';
    keyboardSink.dispatchEvent(new InputEvent('input', {
      bubbles: true, inputType: 'insertCompositionText', data: '中文', isComposing: true,
    }));
    input('insertText', '!');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '中文!',
      'punctuation during composition did not commit the word before the punctuation');

    await selectAll();
    input('insertText', '🙂');
    if (settings.emojiFont) check(await emojiFont, 'emoji text fallback did not load');
    await frame();
    check(host.WidgetValue(`Input ${JSON.stringify(inputId)}`) === '🙂', 'the text field did not retain the emoji');
    check(hasTextInk(x, y, height), 'the emoji in the text field did not paint');

    const emojiId = settings['smoke.emojiId'];
    if (!emojiId) {
      status.textContent = 'BROWSER-SMOKE-OK: text input and IME';
      return;
    }

    const emojiPage = parseInt(settings['smoke.emojiPage'] ?? '', 10);
    if (Number.isInteger(emojiPage)) host.Navigate(`?page=${emojiPage}`);
    host.PointerMove(rect.width - 8, rect.height / 2); // scroll the page, not the terminal or the log
    await frame();
    let colorPixels = 0;
    for (let i = 0; i < 18 && colorPixels < 20; i++) {
      const [left, top, w, h] = host.WidgetBounds(emojiId);
      const topVisible = Math.max(0, top);
      const visibleHeight = Math.min(rect.height, top + h) - topVisible;
      if (w > 0 && visibleHeight > 20) {
        const pixels = readRegion(left, topVisible, w, visibleHeight);
        colorPixels = 0;
        for (let j = 0; j < pixels.length; j += 4) {
          const r = pixels[j], g = pixels[j + 1], b = pixels[j + 2];
          if (r > 160 && g > 100 && r > b + 70 && g > b + 45) colorPixels++;
        }
      }
      if (colorPixels < 20) {
        host.Scroll(-6, 0);
        await frame();
      }
    }
    check(colorPixels >= 20, 'the Tools page picker did not display color emoji');
    status.textContent = 'BROWSER-SMOKE-OK: text input, clipboard, IME anchor and commit, font fallback, and emoji';
  } catch (error) {
    status.style.display = 'grid';
    status.textContent = `BROWSER-SMOKE-FAIL: ${error.message}`;
    console.error(error);
  }
}

function preventBrowserNavigation(event) {
  if (event.code === 'Tab' || event.code.startsWith('Arrow') || event.code === 'PageUp'
      || event.code === 'PageDown' || event.code === 'Home' || event.code === 'End'
      || ((event.ctrlKey || event.metaKey) && ['KeyJ', 'KeyK'].includes(event.code))) {
    event.preventDefault();
  }
}

export async function start(exports) {
  host = exports;
  try {
    // The surface has to exist before the first frame, so the renderer is chosen here. A failed
    // request leaves the canvas free to take a 2d context afterwards, which is the fallback.
    for (let attempt = 0; wantGpu && !gpu && attempt < 12; attempt++) {
      try {
        gpu = new GLRenderer(canvas, keepBuffer);
      } catch (error) {
        gpu = null;
        if (attempt === 11) console.error('WebGL2 renderer failed to initialize:', error);
        else await new Promise(resolve => setTimeout(resolve, 250));
      }
    }
    host.Initialize(!!gpu, smoke);
    if (!gpu) {
      context = canvas.getContext('2d', { alpha: false });
      if (!context) throw new Error('neither WebGL2 nor a 2d context is available');
    }
    settings = {
      title: host.Setting('title'),
      cjkFont: host.Setting('cjkFont'),
      emojiFont: host.Setting('emojiFont'),
      // The app-owned page declares its test fixture. None of these are managed options.
      'smoke.inputId': document.documentElement.dataset.cuiSmokeInputId,
      'smoke.inputPage': document.documentElement.dataset.cuiSmokeInputPage,
      'smoke.emojiId': document.documentElement.dataset.cuiSmokeEmojiId,
      'smoke.emojiPage': document.documentElement.dataset.cuiSmokeEmojiPage,
    };
    if (settings.title) document.title = settings.title;
    // What the smoke test reads pixels with. It must not call getContext itself: on a canvas
    // without a context that would create a 2d one and lock the canvas out of webgl2.
    document.documentElement.dataset.renderer = gpu ? 'webgl2' : '2d';
    if (query.has('debug')) {
      window.__cui = { get gpu() { return gpu; }, textures, get host() { return host; } };
    }

    const inputPage = parseInt(settings['smoke.inputPage'] ?? '', 10);
    if (smoke && Number.isInteger(inputPage)) host.Navigate(`?page=${inputPage}`);
    else host.Navigate(location.pathname + location.search + location.hash);
    const navigate = () => host.Navigate(location.pathname + location.search + location.hash);
    window.addEventListener('popstate', navigate);
    window.addEventListener('hashchange', navigate);

    // Keep the browser's pan/zoom gestures off the canvas even if a custom page stylesheet
    // omits the rule; the touch handlers below translate vertical drags to CUI scrolling.
    canvas.style.touchAction = 'none';
    resize();
    new ResizeObserver(resize).observe(canvas);
    window.addEventListener('resize', resize, { passive: true });
    // Browsers that do not honour interactive-widget=resizes-content leave the layout
    // viewport full height under the soft keyboard and only shrink the visual viewport.
    // Fit the app above the keyboard there, and restore the full height when it closes.
    let visualHeight = 0;
    function syncVisualViewport() {
      const view = window.visualViewport;
      if (!view) return;
      const covered = innerHeight - view.height;
      const next = Math.abs(view.scale - 1) <= 0.01 && covered > 80 ? Math.round(view.height) : 0;
      if (next !== visualHeight) {
        visualHeight = next;
        if (next !== 0) document.documentElement.style.setProperty('--cui-viewport-height', `${next}px`);
        else document.documentElement.style.removeProperty('--cui-viewport-height');
        resize();
      } else {
        placeIme();
      }
    }
    syncVisualViewport();
    window.visualViewport?.addEventListener('resize', syncVisualViewport);
    window.visualViewport?.addEventListener('scroll', placeIme);

    function pointerPoint(event) {
      const rect = canvas.getBoundingClientRect();
      return [event.clientX - rect.left, event.clientY - rect.top];
    }
    function movePointer(event) {
      const [x, y] = pointerPoint(event);
      host.PointerMove(x, y);
    }
    // A touch pointer has no hover: after pointerup the browser also sends pointerleave
    // with buttons 0. Clearing CUI's hover there moves the pointer outside before the
    // release frame, so a tap never reports a click.
    let touch = null;
    let hoverClear = 0;
    // Slightly larger than the platform's ~8 px tap slop: a fingertip rolls a little as it
    // lifts, and treating that as a scroll turns ordinary taps into cancelled presses.
    const TOUCH_SLOP = 12;
    // A quick swipe keeps moving after the finger lifts, slowing to rest instead of stopping
    // on the release frame. Samples over the last 100 ms set the release velocity; an
    // exponential decay then feeds the remaining distance to the locked scroll area.
    const FLING_WINDOW_MS = 100;
    const FLING_MIN_PX_PER_MS = 0.15;
    const FLING_STOP_PX_PER_MS = 0.025;
    const FLING_TIME_CONSTANT_MS = 300;
    let fling = null;
    let flingFrame = 0;
    function stopFling() {
      if (flingFrame) cancelAnimationFrame(flingFrame);
      flingFrame = 0;
      fling = null;
    }
    function endTouchScroll() {
      stopFling();
      host.TouchScrollEnd();
    }
    function flingStep(timestamp) {
      flingFrame = 0;
      const state = fling;
      if (!state) return;
      const dt = Math.min(50, Math.max(0, timestamp - state.time));
      state.time = timestamp;
      const velocity = state.velocity * Math.exp(-dt / FLING_TIME_CONSTANT_MS);
      const distance = (state.velocity - velocity) * FLING_TIME_CONSTANT_MS;
      state.velocity = velocity;
      const room = distance === 0
        || (state.axis === 'x' ? host.TouchScrollMove(distance, 0) : host.TouchScrollMove(0, distance));
      if (!room || Math.abs(state.velocity) < FLING_STOP_PX_PER_MS) {
        fling = null;
        host.TouchScrollEnd();
      } else {
        flingFrame = requestAnimationFrame(flingStep);
      }
    }
    function startFling(velocity, axis) {
      if (!Number.isFinite(velocity) || Math.abs(velocity) < FLING_MIN_PX_PER_MS) return false;
      stopFling();
      if (hoverClear) {
        cancelAnimationFrame(hoverClear);
        hoverClear = 0;
      }
      fling = { velocity, axis, time: performance.now() };
      flingFrame = requestAnimationFrame(flingStep);
      return true;
    }
    // event.timeStamp uses the performance.now() origin in current engines and epoch ms in older
    // ones; subtract the origin so both clocks feed the same velocity window as rAF.
    const timeOrigin = typeof performance.timeOrigin === 'number'
      ? performance.timeOrigin
      : Date.now() - performance.now();
    function eventTime(event) {
      const time = event.timeStamp;
      return time > 1e12 ? time - timeOrigin : time;
    }
    function addTouchSample(samples, x, y, time) {
      samples.push({ t: time, x, y });
      const cutoff = time - FLING_WINDOW_MS;
      while (samples.length > 2 && samples[1].t < cutoff) samples.shift();
    }
    function releaseVelocity(samples, x, y, time, axis) {
      if (!samples.length) return 0;
      const cutoff = time - FLING_WINDOW_MS;
      let first = samples.length - 1;
      while (first > 0 && samples[first - 1].t >= cutoff) first--;
      if (samples[first].t < cutoff) first = samples.length - 1;
      const dt = time - samples[first].t;
      const delta = axis === 'x' ? x - samples[first].x : y - samples[first].y;
      return dt > 0 ? delta / dt : 0;
    }
    function cancelTouchPress() {
      host.PointerLeave();
      for (let button = 0; button < 3; button++) host.PointerUp(button);
    }
    function cancelTouchState() {
      endTouchScroll();
      touch = null;
      if (hoverClear) {
        cancelAnimationFrame(hoverClear);
        hoverClear = 0;
      }
    }
    function cancelTouchGesture() {
      cancelTouchState();
      cancelTouchPress();
    }
    // Keep the pointer over the control for the frame that reports the click or release,
    // then clear hover: a finger does not hover after it lifts.
    function clearHoverAfterRelease() {
      if (hoverClear || fling) return;
      hoverClear = requestAnimationFrame(() => {
        hoverClear = 0;
        if (!touch && !fling) host.PointerLeave();
      });
    }
    // Scrolling starts by lifting the press outside the canvas, so a control under the finger
    // never sees a drag or a release click, and locks the CUI scroll area at the touch point.
    // Horizontal drags stay with controls unless a horizontal scroll area can move that way.
    function beginScroll(x, y, dx, dy, axis) {
      const ax = axis === 'x' ? dx : 0;
      const ay = axis === 'y' ? dy : 0;
      const locked = host.TouchScrollBegin(x, y, ax, ay);
      if (axis === 'x' && !locked) return false;
      touch.mode = 'scroll';
      touch.axis = axis;
      touch.scrolling = locked;
      cancelTouchPress();
      if (locked && (ax !== 0 || ay !== 0)) host.TouchScrollMove(ax, ay);
      return true;
    }
    function moveTouch(event) {
      const [x, y] = pointerPoint(event);
      addTouchSample(touch.samples, x, y, eventTime(event));
      if (touch.mode === 'pending') {
        const dx = x - touch.x, dy = y - touch.y;
        if (Math.hypot(dx, dy) <= TOUCH_SLOP) return;
        // Vertical drags scroll the view under the finger; horizontal drags stay with CUI
        // unless a horizontal scroll area can take that direction.
        const axis = Math.abs(dy) >= Math.abs(dx) ? 'y' : 'x';
        touch.x = x; touch.y = y;
        if (!beginScroll(x, y, dx, dy, axis)) {
          touch.mode = 'drag';
          host.PointerMove(x, y);
        }
        return;
      }
      const dx = x - touch.x, dy = y - touch.y;
      touch.x = x; touch.y = y;
      if (touch.mode === 'scroll') {
        if (touch.scrolling) {
          if (touch.axis === 'x') {
            if (dx !== 0) host.TouchScrollMove(dx, 0);
          } else if (dy !== 0) {
            host.TouchScrollMove(0, dy);
          }
        }
      } else {
        host.PointerMove(x, y);
      }
    }
    function moveTouchEvent(event) {
      // At a high touch report rate several moves arrive coalesced into one pointermove; use
      // each sample so drags stay smooth and the fling velocity sees the real input cadence.
      if (typeof event.getCoalescedEvents === 'function') {
        const coalesced = event.getCoalescedEvents();
        if (coalesced.length) {
          for (const sample of coalesced) moveTouch(sample);
          const last = coalesced[coalesced.length - 1];
          if (last.clientX !== event.clientX || last.clientY !== event.clientY
              || last.timeStamp !== event.timeStamp) {
            moveTouch(event);
          }
          return;
        }
      }
      moveTouch(event);
    }
    canvas.addEventListener('pointermove', event => {
      if (event.pointerType === 'touch') {
        if (touch?.id === event.pointerId) moveTouchEvent(event);
        return;
      }
      movePointer(event);
    });
    canvas.addEventListener('pointerdown', event => {
      if (event.pointerType === 'mouse' && event.button > 2) return;
      // Tapping elsewhere commits an active IME preedit before CUI can move focus.
      flushComposition();
      if (event.pointerType === 'touch') {
        if (touch) {   // the first finger owns the press and any scroll gesture
          event.preventDefault();
          return;
        }
        endTouchScroll();
        if (hoverClear) {
          cancelAnimationFrame(hoverClear);
          hoverClear = 0;
        }
        try { canvas.setPointerCapture(event.pointerId); } catch { /* synthetic smoke-test pointer */ }
        if (document.activeElement !== keyboardSink) canvas.focus({ preventScroll: true });
        const [x, y] = pointerPoint(event);
        touch = { id: event.pointerId, mode: 'pending', x, y, samples: [] };
        addTouchSample(touch.samples, x, y, eventTime(event));
        host.PointerMove(x, y);
        host.PointerDown(0);
        event.preventDefault();
        return;
      }
      endTouchScroll();
      try { canvas.setPointerCapture(event.pointerId); } catch { /* synthetic smoke-test pointer */ }
      if (document.activeElement !== keyboardSink) canvas.focus({ preventScroll: true });
      movePointer(event);
      host.PointerDown(buttonCode(event.button));
      event.preventDefault();
    });
    canvas.addEventListener('pointerup', event => {
      if (event.pointerType === 'touch') {
        if (touch?.id !== event.pointerId) return;
        const gesture = touch.mode;
        const lastX = touch.x, lastY = touch.y;
        const axis = touch.axis;
        const scrolling = touch.scrolling;
        const samples = touch.samples;
        const [x, y] = pointerPoint(event);
        const time = eventTime(event);
        touch = null;
        if (gesture === 'scroll') {
          const dx = x - lastX, dy = y - lastY;
          if (scrolling) {
            if (axis === 'x') {
              if (dx !== 0) host.TouchScrollMove(dx, 0);
            } else if (dy !== 0) {
              host.TouchScrollMove(0, dy);
            }
          }
          const velocity = releaseVelocity(samples, x, y, time, axis);
          if (!scrolling || !startFling(velocity, axis)) {
            endTouchScroll();
          }
        } else {
          movePointer(event);
          host.PointerUp(0);
          clearHoverAfterRelease();
        }
        event.preventDefault();
        return;
      }
      if (event.pointerType === 'mouse' && event.button > 2) return;
      movePointer(event);
      host.PointerUp(buttonCode(event.button));
      if (event.pointerType !== 'mouse') clearHoverAfterRelease();
    });
    canvas.addEventListener('pointercancel', event => {
      if (event.pointerType === 'touch' && touch?.id !== event.pointerId) {
        endTouchScroll();   // a cancelled touch after release must not leave a fling coasting
        return;
      }
      cancelTouchGesture();
    });
    canvas.addEventListener('lostpointercapture', event => {
      // Capture can be lost before pointerup/pointercancel (window switch, browser gesture);
      // a normal release has already cleared touch when this fires.
      if (touch?.id === event.pointerId) {
        cancelTouchGesture();
      }
    });
    canvas.addEventListener('pointerleave', event => {
      // Touch has no hover and its leave follows pointerup; a pen's leave does the same on a tap.
      if (event.buttons === 0 && event.pointerType !== 'touch'
          && !(event.pointerType === 'pen' && hoverClear)) {
        host.PointerLeave();
      }
    });
    canvas.addEventListener('contextmenu', event => event.preventDefault());
    canvas.addEventListener('wheel', event => {
      endTouchScroll();
      const unit = event.deltaMode === WheelEvent.DOM_DELTA_LINE ? 16
        : event.deltaMode === WheelEvent.DOM_DELTA_PAGE ? canvas.clientHeight : 1;
      host.Scroll(-event.deltaY * unit / 100, event.deltaX * unit / 100);
      event.preventDefault();
    }, { passive: false });

    const ownsKeyboard = element => element === canvas || element === keyboardSink;
    const held = new Set();
    let pasteMods = 0;
    // The hidden textarea owns the IME preedit; CUI receives one committed string per
    // composition. Android keyboards vary in when (or whether) compositionend arrives and
    // may report Enter/Backspace only through beforeinput, so commits are reconciled from
    // the DOM value, flushed on explicit commit/focus loss, and echoed input is ignored.
    let compositionData = '';
    let compositionCommitted = false;
    let compositionEcho = '';
    let compositionEchoTimer = 0;
    function clearCompositionEcho() {
      compositionEcho = '';
      if (compositionEchoTimer) {
        clearTimeout(compositionEchoTimer);
        compositionEchoTimer = 0;
      }
    }
    function rememberCompositionEcho(text) {
      clearCompositionEcho();
      if (!text) return;
      compositionEcho = text;
      compositionEchoTimer = setTimeout(() => {
        compositionEcho = '';
        compositionEchoTimer = 0;
      }, 200);
    }
    function consumeCompositionEcho(text, inputType) {
      if (!compositionEcho) return false;
      const echo = compositionEcho;
      const fromComposition = inputType === 'insertCompositionText' || inputType === 'insertFromComposition';
      const plainText = inputType === 'insertText' || inputType === 'insertReplacementText';
      const sameText = text === echo
        || (typeof text === 'string' && text.startsWith(echo) && !/\S/.test(text.slice(echo.length)));
      // A plain insertText is a fresh edit (for example the next Gboard candidate), not a
      // repeated composition event, even when it happens to carry the same characters.
      if (fromComposition || (!plainText && sameText)) return true;
      clearCompositionEcho();
      return false;
    }
    function tapKey(code, mods = 0) {
      host.KeyDown(code, mods);
      host.KeyUp(code, mods);
    }
    function sendDelete(inputType) {
      tapKey(inputType.includes('Forward') ? 'Delete' : 'Backspace',
        inputType.includes('Word') ? 2 : 0);
    }
    function compositionText(data) {
      const dom = keyboardSink.value.replace(/\r?\n+$/, '');
      const typed = typeof data === 'string' ? data : '';
      const known = compositionData.replace(/\r?\n+$/, '');
      if (/\S/.test(dom)) {
        if (/\S/.test(typed) && dom.startsWith(typed) && !/\S/.test(dom.slice(typed.length))) {
          return typed;
        }
        return dom;
      }
      if (/\S/.test(typed)) return typed;
      if (/\S/.test(known)) return known;
      return typed || dom || known;
    }
    function commitComposition(text) {
      if (!text || compositionCommitted) return false;
      compositionCommitted = true;
      rememberCompositionEcho(text);
      if (caret) typeText(text);
      return true;
    }
    function clearCompositionView() {
      keyboardSink.classList.remove('composing');
      keyboardSink.value = '';
      keyboardSink.style.width = '';
    }
    function flushComposition() {
      if (!composing) return false;
      const committed = commitComposition(compositionText());
      composing = false;
      compositionCommitted = false;
      compositionData = '';
      clearCompositionView();
      placeIme();
      return committed;
    }
    function finishComposition(data) {
      if (!composing) {
        clearCompositionView();
        placeIme();
        return;
      }
      const text = compositionText(data);
      if (!compositionCommitted && text) commitComposition(text);
      composing = false;
      compositionCommitted = false;
      compositionData = '';
      clearCompositionView();
      placeIme();
    }
    function pasteText(text) {
      const mods = pasteMods || 2;
      pasteMods = 0;
      host.PasteClipboard(text ?? '');
      host.KeyDown('KeyV', mods);
      host.KeyUp('KeyV', mods);
    }
    function loseFocus() {
      flushComposition();
      held.clear();
      host.Focus(false);
    }
    for (const element of [canvas, keyboardSink]) {
      // Moving focus from the canvas to its editor is not a focus loss in CUI.
      element.addEventListener('focus', event => {
        if (!ownsKeyboard(event.relatedTarget)) host.Focus(true);
      });
      element.addEventListener('blur', event => {
        flushComposition();
        if (!ownsKeyboard(event.relatedTarget)) loseFocus();
      });
      element.addEventListener('keydown', event => {
        // A fresh key is a new edit, not a late echo of the last composition commit.
        clearCompositionEcho();
        const enter = event.key === 'Enter' || event.code === 'Enter' || event.keyCode === 13;
        // Some IMEs send their first key before compositionstart with keyCode 229, and
        // Gboard keeps Enter/Backspace inside the composition even when keyCode is 229.
        if (composing || event.isComposing || event.keyCode === 229) {
          if (composing && enter) {
            event.preventDefault();
            if (!flushComposition()) tapKey('Enter', modifiers(event));
          }
          return;
        }
        if ((event.ctrlKey || event.metaKey) && event.code === 'KeyV') {
          pasteMods = modifiers(event);
          // The browser only delivers a paste event to an editable target. Restore the
          // hidden textarea if focus drifted while CUI still owns a text caret.
          if (caret && document.activeElement !== keyboardSink) {
            keyboardSink.focus({ preventScroll: true });
          }
          return;   // the browser's paste event follows with the clipboard text
        }
        held.add(event.code);
        host.KeyDown(event.code, modifiers(event));
        // These keys edit CUI through KeyDown; canceling the hidden textarea default keeps
        // the browser from also sending a beforeinput edit for a hardware keyboard.
        if (event.code === 'Backspace' || event.code === 'Delete' || event.code === 'Enter') {
          event.preventDefault();
        }
        // CUI copies through its platform hook; stop the browser's empty DOM selection from
        // clearing the clipboard first.
        if ((event.ctrlKey || event.metaKey) && (event.code === 'KeyC' || event.code === 'KeyX')) {
          event.preventDefault();
        }
        // Type-to-search controls can consume characters without owning a text caret.
        // Only the textarea gets beforeinput, so send printable canvas keys directly.
        if (element === canvas && [...event.key].length === 1
            && ((!event.ctrlKey && !event.metaKey && !event.altKey) || event.getModifierState('AltGraph'))) {
          typeText(event.key);
          event.preventDefault();
        }
        preventBrowserNavigation(event);
      });
      element.addEventListener('keyup', event => {
        if (held.delete(event.code)) host.KeyUp(event.code, modifiers(event));
      });
      element.addEventListener('paste', event => {
        if (composing) return;
        event.preventDefault();
        const text = event.clipboardData?.getData('text/plain') ?? clipboardText;
        pasteText(text);
      });
    }
    window.addEventListener('blur', () => {
      // Switching apps, pulling down system UI or moving focus away commits a preedit,
      // ends the touch gesture and drops any fling instead of resuming it later.
      flushComposition();
      cancelTouchGesture();
      loseFocus();
    });
    document.addEventListener('visibilitychange', () => {
      if (document.hidden) cancelTouchGesture();
    });
    window.addEventListener('focus', () => {
      if (ownsKeyboard(document.activeElement)) host.Focus(true);
      placeIme();
    });
    keyboardSink.addEventListener('compositionstart', () => {
      composing = true;
      compositionCommitted = false;
      compositionData = '';
      clearCompositionEcho();
      keyboardSink.classList.add('composing');
      keyboardSink.style.width = '';
      warmCjkFallback();
    });
    keyboardSink.addEventListener('compositionupdate', event => {
      if (!composing) {
        composing = true;
        compositionCommitted = false;
        clearCompositionEcho();
        keyboardSink.classList.add('composing');
        warmCjkFallback();
      }
      compositionData = keyboardSink.value || event.data || compositionData;
    });
    keyboardSink.addEventListener('compositionend', event => finishComposition(event.data));
    keyboardSink.addEventListener('input', event => {
      if (!composing && event.isComposing) {
        composing = true;
        compositionCommitted = false;
        clearCompositionEcho();
        keyboardSink.classList.add('composing');
        warmCjkFallback();
      }
      if (composing || event.isComposing) {
        compositionData = keyboardSink.value || event.data || compositionData;
        keyboardSink.style.width = '1px';
        keyboardSink.style.width = `${keyboardSink.scrollWidth + 2}px`;
        return;
      }
      const text = keyboardSink.value;
      keyboardSink.value = '';
      keyboardSink.style.width = '';
      if (!text) return;
      if (consumeCompositionEcho(text, event.inputType)) return;
      // Dictation, autofill and some IME commits mutate the field without a cancelable
      // beforeinput; whatever remains in the DOM is text the user committed.
      typeText(text);
    });
    keyboardSink.addEventListener('beforeinput', event => {
      const type = event.inputType;
      if (!composing && event.isComposing) {
        composing = true;
        compositionCommitted = false;
        clearCompositionEcho();
        compositionData = keyboardSink.value || event.data || '';
        keyboardSink.classList.add('composing');
        warmCjkFallback();
      }
      const editing = composing || event.isComposing;
      if (editing) {
        if (type === 'insertLineBreak' || type === 'insertParagraph') {
          event.preventDefault();
          if (!flushComposition()) tapKey('Enter');
        } else if (type === 'insertText' || type === 'insertReplacementText' || type === 'insertFromPaste') {
          // A plain text insertion while the IME still holds a composition is a commit
          // (Gboard sends the confirming space or punctuation this way). Commit the
          // preedit first instead of merging it into the DOM composition.
          event.preventDefault();
          flushComposition();
          if (type === 'insertFromPaste') {
            const text = event.dataTransfer?.getData('text/plain') ?? event.data ?? clipboardText;
            pasteText(text);
          } else {
            typeText(event.data);
          }
        } else if (type.startsWith('delete') && !keyboardSink.value) {
          // Gboard can keep an empty composition open while the next Backspace should
          // delete committed text behind it.
          event.preventDefault();
          sendDelete(type);
        }
        // Other preedit edits belong to the DOM; input events track the visible preedit.
        return;
      }
      if ((type === 'insertText' || type === 'insertReplacementText'
           || type === 'insertCompositionText' || type === 'insertFromComposition')
          && consumeCompositionEcho(event.data ?? keyboardSink.value, type)) {
        event.preventDefault();
        keyboardSink.value = '';
        keyboardSink.style.width = '';
        return;
      }
      if (type === 'insertText' || type === 'insertReplacementText') {
        typeText(event.data);
        event.preventDefault();
      } else if (type === 'insertCompositionText' || type === 'insertFromComposition') {
        // Some Android IMEs dispatch the first composition update before compositionstart.
        composing = true;
        compositionCommitted = false;
        clearCompositionEcho();
        compositionData = event.data || keyboardSink.value || compositionData;
        keyboardSink.classList.add('composing');
        warmCjkFallback();
      } else if (type === 'insertFromPaste') {
        event.preventDefault();
        const text = event.dataTransfer?.getData('text/plain') ?? event.data ?? clipboardText;
        pasteText(text);
      } else if (type.startsWith('delete')) {
        event.preventDefault();
        sendDelete(type);
      } else if (type === 'insertLineBreak' || type === 'insertParagraph') {
        event.preventDefault();
        tapKey('Enter');
      }
    });
    window.addEventListener('pagehide', () => {
      cancelTouchState();
      host?.Shutdown();
    }, { once: true });

    if (smoke) status.style.display = 'none';
    else status.remove();
    requestAnimationFrame(animationFrame);
    if (smoke) void runSmoke();
  } catch (error) {
    report(`CuiSharp browser startup failed: ${error}\n${error?.stack ?? ''}`);
  }
}

export const ime = { place: setCaret };
export const emoji = { draw: drawEmoji };
export const clipboard = { set: writeClipboard };
export const background = { set: setPageBackground };

// CUI sends its cleared framebuffer color packed as R | G << 8 | B << 16. The menu/theme
// surround uses it so safe-area bands and browser chrome match whatever theme the app draws.
function setPageBackground(rgb) {
  const r = rgb & 255, g = (rgb >> 8) & 255, b = (rgb >> 16) & 255;
  const hex = `#${((1 << 24) | (r << 16) | (g << 8) | b).toString(16).slice(1)}`;
  document.documentElement.style.setProperty('--cui-background', hex);
  const meta = document.querySelector('meta[name="theme-color"]');
  if (meta) meta.content = hex;
}

/** Puts a startup or frame failure on the page, and in the console for the harness. */
export function report(text) {
  if (!status) return;
  status.textContent = text;
  status.style.display = 'grid';
  status.dataset.state = 'failed';
  if (!status.isConnected) document.body.append(status);
  console.error(text);
}

export function fail(message) {
  report(`BROWSER-SMOKE-FAIL ${message}`);
}
