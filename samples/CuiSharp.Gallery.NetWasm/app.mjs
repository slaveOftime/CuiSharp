// The page's entry point: open the compiled gallery, then hand it the host services.
//
// app.host.mjs is supplied here rather than declared as a build item, because the build would
// bundle its own copy and the page needs *this* instance: it owns the canvas, the framebuffer
// view and the editing proxy, so a second copy would be a second set of them.
import { open } from "./browser/CuiSharp.Gallery.NetWasm.mjs";
import * as services from "./app.host.mjs";

const status = document.querySelector("#status");
function report(error) {
  status.textContent = `CuiSharp gallery did not start: ${error}`;
  status.style.display = "grid";
  status.dataset.state = "failed";
  console.error(error);
}

window.addEventListener("unhandledrejection", event => report(event.reason));

try {
  const host = await open({ modules: { "app.host": services } });
  await services.start(host);
} catch (error) {
  report(error);
}
