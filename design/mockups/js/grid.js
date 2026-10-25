// AG Grid Community with the shared token theme (tokens/generated/ag-grid-theme.js).
import { gridParams, comfortableRow } from '../tokens/ag-grid-theme.js';

const { createGrid, themeQuartz, ModuleRegistry, AllCommunityModule } = window.agGrid;
if (ModuleRegistry && AllCommunityModule) ModuleRegistry.registerModules([AllCommunityModule]);

export function grid(el, options, { comfortable = false } = {}) {
  const params = comfortable ? { ...gridParams, rowHeight: comfortableRow } : gridParams;
  return createGrid(el, {
    theme: themeQuartz.withParams(params),
    animateRows: false,
    suppressCellFocus: false,
    defaultColDef: { sortable: true, resizable: true, suppressHeaderMenuButton: true },
    ...options,
  });
}

// Render a cell from one of the ui.js helpers (they return escaped markup).
export const cell = (fn) => (p) => String(fn(p.data, p));
