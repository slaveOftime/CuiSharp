// .NET WebAssembly bootstrap: load the runtime, expose the browser service module to C#,
// run the app's entry point (which configures CuiBrowserHost), then start the page loop.
import { dotnet } from './_framework/dotnet.js';
import * as browser from './cui-browser.mjs';
import { start, report } from './cui-page.mjs';

window.addEventListener('unhandledrejection', event => report(event.reason));

try {
  const runtime = await dotnet.create();
  runtime.setModuleImports('cui.browser', browser);
  await runtime.runMain();
  const exports = await runtime.getAssemblyExports(runtime.getConfig().mainAssemblyName);
  const host = exports.CuiSharp.Browser.CuiBrowserInterop;
  if (!host) throw new Error('the app did not export CuiSharp.Browser.CuiBrowserInterop');
  await start(host);
} catch (error) {
  report(`CuiSharp browser startup failed: ${error}\n${error?.stack ?? ''}`);
}
