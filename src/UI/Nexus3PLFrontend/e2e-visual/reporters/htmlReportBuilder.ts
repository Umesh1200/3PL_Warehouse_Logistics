import fs from 'node:fs';
import path from 'node:path';
import { RouteCaptureResult, VisualFinding, VisualQaSummary } from '../helpers/types';

function escapeHtml(raw: unknown): string {
  return String(raw ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

/**
 * Generates a self-contained, offline-capable, HTML-escaped local report viewer
 * (visual-qa-results/<run-id>/report.html). Zero external CDNs or hosted services.
 */
export function writeHtmlReport(
  outDir: string,
  summary: VisualQaSummary,
  captures: RouteCaptureResult[],
  findings: VisualFinding[],
): string {
  const safeData = JSON.stringify({ summary, captures, findings })
    .replace(/</g, '\\u003c')
    .replace(/>/g, '\\u003e')
    .replace(/&/g, '\\u0026');

  const html = `<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8" />
<meta name="viewport" content="width=device-width, initial-scale=1.0" />
<title>Nexus3PL Visual QA Report — ${escapeHtml(summary.runId)}</title>
<style>
  body { font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", Roboto, sans-serif; margin: 0; background: #f5f7fa; color: #101828; }
  header { background: #101828; color: #fff; padding: 16px 24px; display: flex; justify-content: space-between; align-items: center; }
  header h1 { margin: 0; font-size: 18px; font-weight: 600; }
  .meta { font-size: 12px; color: #cbd5e1; }
  main { padding: 20px 24px; max-width: 1600px; margin: 0 auto; }
  .kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 12px; margin-bottom: 20px; }
  .kpi { background: #fff; border: 1px solid #e4e7ec; border-radius: 6px; padding: 12px 14px; }
  .kpi .lbl { font-size: 11px; color: #475467; font-weight: 600; text-transform: uppercase; letter-spacing: 0.04em; }
  .kpi .val { font-size: 22px; font-weight: 700; margin-top: 4px; font-variant-numeric: tabular-nums; }
  .filters { background: #fff; border: 1px solid #e4e7ec; border-radius: 6px; padding: 12px; display: flex; flex-wrap: wrap; gap: 10px; margin-bottom: 16px; align-items: center; }
  .filters select, .filters input { height: 34px; padding: 0 10px; border: 1px solid #d0d5dd; border-radius: 6px; font-size: 13px; background: #fff; }
  .tabs { display: flex; gap: 8px; margin-bottom: 12px; }
  .tabs button { padding: 8px 14px; border-radius: 6px; border: 1px solid #d0d5dd; background: #fff; cursor: pointer; font-weight: 600; font-size: 13px; }
  .tabs button.active { background: #155eef; color: #fff; border-color: #155eef; }
  .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(290px, 1fr)); gap: 14px; }
  .card { background: #fff; border: 1px solid #e4e7ec; border-radius: 6px; overflow: hidden; }
  .card img { width: 100%; height: 170px; object-fit: cover; object-position: top; background: #eef2f6; cursor: pointer; display: block; border-bottom: 1px solid #e4e7ec; }
  .card-body { padding: 10px 12px; font-size: 12px; }
  .badge { display: inline-block; padding: 2px 7px; border-radius: 999px; font-size: 11px; font-weight: 600; }
  .P0, .P1, .failed { background: #fef3f2; color: #b42318; }
  .P2, .blocked { background: #fffaeb; color: #b54708; }
  .P3, .restricted { background: #eff8ff; color: #175cd3; }
  .passed { background: #ecfdf3; color: #067647; }
  table { width: 100%; border-collapse: collapse; background: #fff; border: 1px solid #e4e7ec; border-radius: 6px; overflow: hidden; font-size: 12.5px; }
  th, td { text-align: left; padding: 9px 10px; border-bottom: 1px solid #e4e7ec; vertical-align: top; }
  th { background: #f9fafb; color: #475467; font-weight: 600; }
  .modal { position: fixed; inset: 0; background: rgba(16,24,40,0.85); display: none; align-items: center; justify-content: center; padding: 24px; z-index: 100; }
  .modal.open { display: flex; }
  .modal img { max-width: 95vw; max-height: 90vh; background: #fff; border-radius: 6px; }
  .notice { background: #fffaeb; border: 1px solid #fedf89; color: #7a2e0e; padding: 10px 14px; border-radius: 6px; font-size: 12.5px; margin-bottom: 16px; }
  .hidden { display: none; }
</style>
</head>
<body>
<header>
  <h1>Nexus3PL Automated Visual QA Report</h1>
  <div class="meta">Run: ${escapeHtml(summary.runId)} • SHA: ${escapeHtml(summary.appSha.slice(0, 8))} • Mode: ${escapeHtml(summary.mode)} • ${escapeHtml(summary.browser)}</div>
</header>
<main>
  <div class="notice"><strong>Baseline Status:</strong> ${escapeHtml(summary.baselineStatus)} — Existing screenshots are discovery evidence only and are NOT approved regression baselines.</div>
  <div class="kpis" id="kpis"></div>
  <div class="filters">
    <input id="q" type="search" placeholder="Search route, rule, description..." />
    <select id="fPersona"><option value="">All Personas</option></select>
    <select id="fViewport"><option value="">All Viewports</option></select>
    <select id="fModule"><option value="">All Modules</option></select>
    <select id="fSeverity"><option value="">All Severities</option><option>P0</option><option>P1</option><option>P2</option><option>P3</option></select>
    <select id="fCategory"><option value="">All Categories</option></select>
  </div>
  <div class="tabs">
    <button id="tabShots" class="active">Screenshots (<span id="shotCount">0</span>)</button>
    <button id="tabDefects">Defects (<span id="defectCount">0</span>)</button>
  </div>
  <section id="shotsView" class="grid"></section>
  <section id="defectsView" class="hidden">
    <table><thead><tr><th>ID</th><th>Severity</th><th>Status</th><th>Category</th><th>Route</th><th>Viewport</th><th>Description / Selector</th></tr></thead><tbody id="defectsBody"></tbody></table>
  </section>
</main>
<div id="lightbox" class="modal" onclick="this.classList.remove('open')"><img id="lightboxImg" alt="Preview" /></div>
<script>
const DATA = ${safeData};
const esc = (s) => String(s ?? '').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
const kpis = [
  ['Manifest Routes', DATA.summary.totalManifestRoutes],
  ['Routes Tested', DATA.summary.routesTested],
  ['Coverage', DATA.summary.coveragePercent + '%'],
  ['Screenshots', DATA.summary.screenshotsCaptured],
  ['Viewports', DATA.summary.viewportsTested],
  ['P0 / P1 Findings', DATA.summary.findingsBySeverity.P0 + ' / ' + DATA.summary.findingsBySeverity.P1],
  ['P2 / P3 Findings', DATA.summary.findingsBySeverity.P2 + ' / ' + DATA.summary.findingsBySeverity.P3],
  ['Axe Violations', DATA.summary.accessibilityFindingsCount],
  ['Runtime Errors', DATA.summary.runtimeErrorsCount],
];
document.getElementById('kpis').innerHTML = kpis.map(([l,v]) => '<div class="kpi"><div class="lbl">'+esc(l)+'</div><div class="val">'+esc(v)+'</div></div>').join('');
const fillSel = (id, vals) => { const el = document.getElementById(id); [...new Set(vals)].sort().forEach(v => { const o = document.createElement('option'); o.value = v; o.textContent = v; el.appendChild(o); }); };
fillSel('fPersona', DATA.captures.map(c => c.persona));
fillSel('fViewport', DATA.captures.map(c => c.viewport));
fillSel('fModule', DATA.captures.map(c => c.module));
fillSel('fCategory', DATA.findings.map(f => f.category));
const render = () => {
  const q = document.getElementById('q').value.toLowerCase();
  const fp = document.getElementById('fPersona').value;
  const fv = document.getElementById('fViewport').value;
  const fm = document.getElementById('fModule').value;
  const fs = document.getElementById('fSeverity').value;
  const fc = document.getElementById('fCategory').value;
  const shots = DATA.captures.filter(c => (!fp || c.persona===fp) && (!fv || c.viewport===fv) && (!fm || c.module===fm) && (!q || (c.route+' '+c.name).toLowerCase().includes(q)));
  const defs = DATA.findings.filter(f => (!fp || f.persona===fp) && (!fv || f.viewport===fv) && (!fs || f.severity===fs) && (!fc || f.category===fc) && (!q || (f.route+' '+f.description+' '+(f.selector||'')).toLowerCase().includes(q)));
  document.getElementById('shotCount').textContent = shots.length;
  document.getElementById('defectCount').textContent = defs.length;
  document.getElementById('shotsView').innerHTML = shots.map(c => '<div class="card">'+(c.screenshotPath ? '<img loading="lazy" src="'+esc(c.screenshotPath)+'" onclick="document.getElementById(\\'lightboxImg\\').src=this.src;document.getElementById(\\'lightbox\\').classList.add(\\'open\\')" />' : '<div style="padding:20px;color:#667085;">No screenshot</div>')+'<div class="card-body"><div><strong>'+esc(c.routeId)+'</strong> '+esc(c.name)+'</div><div style="color:#475467;margin:3px 0;">'+esc(c.persona)+' • '+esc(c.viewport)+' • '+esc(c.state)+'</div><span class="badge '+esc(c.outcome)+'">'+esc(c.outcome)+'</span> • Findings: '+esc(c.findingsCount)+' • Axe: '+esc(c.axeViolationsCount)+'</div></div>').join('');
  document.getElementById('defectsBody').innerHTML = defs.map(f => '<tr><td><code>'+esc(f.id)+'</code></td><td><span class="badge '+esc(f.severity)+'">'+esc(f.severity)+'</span></td><td>'+esc(f.status)+'</td><td>'+esc(f.category)+'</td><td>'+esc(f.route)+'</td><td>'+esc(f.viewport)+'</td><td>'+esc(f.description)+(f.selector ? '<br/><code>'+esc(f.selector)+'</code>' : '')+'</td></tr>').join('');
};
['q','fPersona','fViewport','fModule','fSeverity','fCategory'].forEach(id => document.getElementById(id).addEventListener('input', render));
document.getElementById('tabShots').onclick = () => { document.getElementById('shotsView').classList.remove('hidden'); document.getElementById('defectsView').classList.add('hidden'); document.getElementById('tabShots').classList.add('active'); document.getElementById('tabDefects').classList.remove('active'); };
document.getElementById('tabDefects').onclick = () => { document.getElementById('defectsView').classList.remove('hidden'); document.getElementById('shotsView').classList.add('hidden'); document.getElementById('tabDefects').classList.add('active'); document.getElementById('tabShots').classList.remove('active'); };
render();
</script>
</body>
</html>`;

  const filePath = path.join(outDir, 'report.html');
  fs.writeFileSync(filePath, html, 'utf8');
  return filePath;
}
