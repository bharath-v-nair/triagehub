/** Written into index.html by the hosted demo's image alone (deploy/hosted/Dockerfile); check-no-demo.mjs refuses it elsewhere. */
const DEMO_MARK = 'meta[name="triagehub-demo"]';

/** The hosted demo (ADR 0052). Known before the first screen, also while its server sleeps, and never asked of a server. */
export const demoOn = (): boolean => document.querySelector(DEMO_MARK) !== null;

/** The demo bar's height, which the shell and the TVs leave free (app.css `--demo-h`). */
export const DEMO_BAR_PX = 56;
