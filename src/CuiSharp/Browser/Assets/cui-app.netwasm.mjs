// NetWasm bootstrap: open the generated page module, supply the browser service module to C#,
// then start the shared page loop. deployment.json names the generated module so any assembly
// name works without a build-time substitution.
import * as browser from './cui-browser.mjs';
import { start, report } from './cui-page.mjs';

window.addEventListener('unhandledrejection', event => report(event.reason));

try {
  const deploymentResponse = await fetch(new URL('./browser/deployment.json', import.meta.url));
  if (!deploymentResponse.ok) throw new Error(`HTTP ${deploymentResponse.status} for browser/deployment.json`);
  const deployment = await deploymentResponse.json();
  const adapter = deployment.artifacts.find(artifact => artifact.role === 'raw-adapter')?.relativePath;
  if (!adapter) throw new Error('browser/deployment.json has no raw-adapter artifact');
  const moduleName = adapter.replace(/\.raw-adapter\.mjs$/, '.mjs');
  const { open } = await import(new URL(`./browser/${moduleName}`, import.meta.url).href);
  const host = await open({ modules: { 'cui.browser': browser } });
  await start(host);
} catch (error) {
  report(`CuiSharp browser startup failed: ${error}\n${error?.stack ?? ''}`);
}
