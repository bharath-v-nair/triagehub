// A chart panel: title, one-sentence summary (the text alternative), chart or table.
import { html, icon } from './ui.js';

export function chartPanel({ id, title, summary, table, showTable = false, height = 'h-56', extra = '' }) {
  return html`<section class="panel flex flex-col min-w-0" aria-labelledby="${id}-t">
    <div class="panel-head"><h2 id="${id}-t" class="panel-title">${title}</h2>
      <button class="btn btn-ghost btn-sm" aria-pressed="${showTable}">${icon('table', 'w-4 h-4')}${showTable ? 'Show chart' : 'Show table'}</button></div>
    <p class="px-4 pt-3 text-sm" id="${id}-s">${summary}</p>${extra}
    ${showTable ? html`<div class="p-4 overflow-auto" tabindex="0" role="region" aria-label="${title}, data table">${table}</div>`
      : html`<div id="${id}" class="${height} w-full px-2" role="img" aria-labelledby="${id}-t ${id}-s"></div>`}
  </section>`;
}

export function dataTable(head, rows) {
  return html`<table class="w-full text-sm text-left num"><thead><tr class="text-muted-foreground">${head.map((h) => html`<th class="py-1 pr-4 font-semibold">${h}</th>`)}</tr></thead>
    <tbody>${rows.map((r) => html`<tr class="border-t border-border">${r.map((c) => html`<td class="py-1 pr-4">${c}</td>`)}</tr>`)}</tbody></table>`;
}
