import fs from 'node:fs';
import path from 'node:path';
import { RouteCaptureResult, VisualFinding, VisualQaSummary } from '../helpers/types';
import { GroupedIssue } from '../helpers/aiReviewPack';

function escapeHtml(raw: unknown): string {
  return String(raw ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

/**
 * Generates a self-contained, offline, HTML-escaped local Visual QA report viewer
 * (visual-qa-results/<run-id>/report.html) with separate capture/readiness/identity/
 * security/a11y/visual metrics, root-cause-grouped findings, side-by-side diff preview,
 * and recording links.
 */
export function writeHtmlReport(
  outDir: string,
  summary: VisualQaSummary,
  captures: RouteCaptureResult[],
  findings: VisualFinding[],
  groupedIssues: GroupedIssue[] = [],
): string {
  const safeData = JSON.stringify({ summary, captures, findings, groupedIssues })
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
  header { background: #101828; color: #fff; padding: 14px 24px; display: flex; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 8px; }
  header h1 { margin: 0; font-size: 17px; font-weight: 600; }
  .meta { font-size: 12px; color: #cbd5e1; }
  main { padding: 18px 24px; max-width: 1680px; margin: 0 auto; }
  .kpis { display: grid; grid-template-columns: repeat(auto-fit, minmax(150px, 1fr)); gap: 10px; margin-bottom: 16px; }
  .kpi { background: #fff; border: 1px solid #e4e7ec; border-radius: 6px; padding: 10px 12px; }
  .kpi .lbl { font-size: 11px; color: #475467; font-weight: 600; }
  .kpi .val { font-size: 20px; font-weight: 700; margin-top: 3px; font-variant-numeric: tabular-nums; }
  .kpi .sub { font-size: 11px; color: #667085; margin-top: 2px; }
  .filters { background: #fff; border: 1px solid #e4e7ec; border-radius: 6px; padding: 10px 12px; display: flex; flex-wrap: wrap; gap: 8px; margin-bottom: 14px; align-items: center; }
  .filters select, .filters input { height: 32px; padding: 0 10px; border: 1px solid #d0d5dd; border-radius: 6px; font-size: 12.5px; background: #fff; }
  .tabs { display: flex; gap: 8px; margin-bottom: 12px; flex-wrap: wrap; }
  .tabs button { padding: 7px 14px; border-radius: 6px; border: 1px solid #d0d5dd; background: #fff; cursor: pointer; font-weight: 600; font-size: 12.5px; }
  .tabs button.active { background: #155eef; color: #fff; border-color: #155eef; }
  .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(300px, 1fr)); gap: 12px; }
  .card { background: #fff; border: 1px solid #e4e7ec; border-radius: 6px; overflow: hidden; }
  .card img { width: 100%; height: 170px; object-fit: cover; object-position: top; background: #eef2f6; cursor: pointer; display: block; border-bottom: 1px solid #e4e7ec; }
  .card-body { padding: 9px 11px; font-size: 12px; }
  .badge { display: inline-block; padding: 2px 7px; border-radius: 999px; font-size: 11px; font-weight: 600; margin-right: 3px; }
  .P0, .P1, .failed { background: #fef3f2; color: #b42318; }
  .P2, .blocked { background: #fffaeb; color: #b54708; }
  .P3, .restricted { background: #eff8ff; color: #175cd3; }
  .passed { background: #ecfdf3; color: #067647; }
  table { width: 100%; border-collapse: collapse; background: #fff; border: 1px solid #e4e7ec; font-size: 12px; }
  th, td { text-align: left; padding: 8px 10px; border-bottom: 1px solid #e4e7ec; vertical-align: top; }
  th { background: #f9fafb; color: #475467; font-weight: 600; }
  .modal { position: fixed; inset: 0; background: rgba(16,24,40,0.88); display: none; align-items: center; justify-content: center; padding: 24px; z-index: 100; }
  .modal.open { display: flex; }
  .modal img { max-width: 95vw; max-height: 90vh; background: #fff; border-radius: 6px; }
  .notice { background: #fffaeb; border: 1px solid #fedf89; color: #7a2e0e; padding: 9px 13px; border-radius: 6px; font-size: 12.5px; margin-bottom: 14px; }
  .diff-row { display: grid; grid-template-columns: repeat(3, 1fr); gap: 8px; margin-top: 8px; }
  .diff-row img { width: 100%; border: 1px solid #e4e7ec; border-radius: 4px; }
  .hidden { display: none; }
</style>
</head>
<body>
<header>
  <h1>Nexus3PL Automated Visual QA Report</h1>
  <div class="meta">Run: ${escapeHtml(summary.runId)} • SHA: ${escapeHtml(summary.appSha.slice(0, 8))} • Harness: ${escapeHtml(summary.harnessVersion)} • Mode: ${escapeHtml(summary.mode)} • ${escapeHtml(summary.browser)}</div>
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
    <select id="fState"><option value="">All States</option></select>
  </div>
  <div class="tabs">
    <button id="tabShots" class="active">Screenshots &amp; Captures (<span id="shotCount">0</span>)</button>
    <button id="tabGroups">Grouped Root Causes (<span id="groupCount">0</span>)</button>
    <button id="tabDefects">Raw Findings (<span id="defectCount">0</span>)</button>
  </div>
  <section id="shotsView" class="grid"></section>
  <section id="groupsView" class="hidden">
    <table><thead><tr><th>Severity</th><th>Rule / Category</th><th>Occurrences</th><th>Routes</th><th>Sample Finding</th></tr></thead><tbody id="groupsBody"></tbody></table>
  </section>
  <section id="defectsView" class="hidden">
    <table><thead><tr><th>ID</th><th>Severity</th><th>Status</th><th>Category</th><th>Persona / State</th><th>Route</th><th>Viewport</th><th>Description / Selector</th></tr></thead><tbody id="defectsBody"></tbody></table>
  </section>
</main>
<div id="lightbox" class="modal" onclick="this.classList.remove('open')"><img id="lightboxImg" alt="Preview" /></div>
<script>
const DATA = ${safeData};
const esc = (s) => String(s ?? '').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
const s = DATA.summary;
const kpis = [
  ['Selected Route Coverage', s.selectedScopeCoveragePercent + '%', s.routesTested + ' / ' + s.selectedRoutesCount + ' routes'],
  ['Combination Coverage', (s.selectedCombinationCoveragePercent ?? s.selectedScopeCoveragePercent) + '%', (s.completedPrimaryCombinations ?? s.capturesTotal) + ' / ' + (s.plannedGlobalCombinations ?? s.capturesTotal) + ' combos (missing: ' + (s.missingCombinations ?? 0) + ')'],
  ['Global Manifest', s.globalManifestCoveragePercent + '%', s.routesTested + ' / ' + s.totalManifestRoutes + ' total routes'],
  ['Identity Verified', s.capturesIdentityVerified + ' / ' + s.capturesTotal, 'Readiness: ' + s.capturesReadinessPassed],
  ['Security Passed', s.capturesSecurityPassed + ' / ' + s.capturesTotal, 'Restricted: ' + s.capturesRestricted],
  ['A11y Coverage', s.a11yCoveragePercent + '%', s.capturesA11yScanned + ' scanned / ' + s.capturesA11ySkipped + ' skipped'],
  ['Interactions', s.interactionsPassed + ' / ' + s.interactionsTested, 'Addl: ' + (s.additionalInteractionCaptures ?? 0) + ' • Rec: ' + (s.recordingRows ?? s.recordingsCaptured)],
  ['Screenshots', s.screenshotsCaptured, s.viewportsTested + ' viewports • dups: ' + (s.duplicateCombinations ?? 0)],
  ['P0 / P1 Findings', s.findingsBySeverity.P0 + ' / ' + s.findingsBySeverity.P1, 'P2: ' + s.findingsBySeverity.P2 + ' • P3: ' + s.findingsBySeverity.P3],
  ['Axe Violations', s.accessibilityFindingsCount, 'Incomplete: ' + s.accessibilityIncompleteCount],
  ['Runtime Errors', s.runtimeErrorsCount, 'Groups: ' + s.groupedDefectsCount],
];
document.getElementById('kpis').innerHTML = kpis.map(([l,v,sub]) => '<div class="kpi"><div class="lbl">'+esc(l)+'</div><div class="val">'+esc(v)+'</div><div class="sub">'+esc(sub)+'</div></div>').join('');
const fillSel = (id, vals) => { const el = document.getElementById(id); [...new Set(vals)].sort().forEach(v => { const o = document.createElement('option'); o.value = v; o.textContent = v; el.appendChild(o); }); };
fillSel('fPersona', DATA.captures.map(c => c.persona));
fillSel('fViewport', DATA.captures.map(c => c.viewport));
fillSel('fModule', DATA.captures.map(c => c.module));
fillSel('fCategory', DATA.findings.map(f => f.category));
fillSel('fState', DATA.captures.map(c => c.state));
const render = () => {
  const q = document.getElementById('q').value.toLowerCase();
  const fp = document.getElementById('fPersona').value;
  const fv = document.getElementById('fViewport').value;
  const fm = document.getElementById('fModule').value;
  const fs = document.getElementById('fSeverity').value;
  const fc = document.getElementById('fCategory').value;
  const fst = document.getElementById('fState').value;
  const shots = DATA.captures.filter(c => (!fp || c.persona===fp) && (!fv || c.viewport===fv) && (!fm || c.module===fm) && (!fst || c.state===fst) && (!q || (c.route+' '+c.name+' '+c.classification).toLowerCase().includes(q)));
  const defs = DATA.findings.filter(f => (!fp || f.persona===fp) && (!fv || f.viewport===fv) && (!fs || f.severity===fs) && (!fc || f.category===fc) && (!fst || f.state===fst) && (!q || (f.route+' '+f.description+' '+(f.selector||'')).toLowerCase().includes(q)));
  const grps = (DATA.groupedIssues || []).filter(g => (!fs || g.severity===fs) && (!q || (g.ruleOrCategory+' '+g.sampleDescription).toLowerCase().includes(q)));
  document.getElementById('shotCount').textContent = shots.length;
  document.getElementById('groupCount').textContent = grps.length;
  document.getElementById('defectCount').textContent = defs.length;
  document.getElementById('shotsView').innerHTML = shots.map(c => {
    const rec = c.recordingPath ? ' • <a href="'+esc(c.recordingPath)+'" target="_blank">Video</a>' : '';
    const diff = c.comparison && c.comparison.diffPath ? '<div class="diff-row"><img src="'+esc(c.comparison.expectedPath)+'" title="Expected"/><img src="'+esc(c.comparison.actualPath)+'" title="Actual"/><img src="'+esc(c.comparison.diffPath)+'" title="Diff"/></div>' : '';
    return '<div class="card">'+(c.screenshotPath ? '<img loading="lazy" src="'+esc(c.screenshotPath)+'" onclick="document.getElementById(\\'lightboxImg\\').src=this.src;document.getElementById(\\'lightbox\\').classList.add(\\'open\\')" />' : '<div style="padding:20px;color:#667085;">No screenshot</div>')+'<div class="card-body"><div><strong>'+esc(c.routeId)+'</strong> '+esc(c.name)+'</div><div style="color:#475467;margin:3px 0;">'+esc(c.persona)+' • '+esc(c.viewport)+' • '+esc(c.state)+'</div><div><span class="badge '+esc(c.outcome)+'">'+esc(c.outcome)+'</span><span class="badge">'+esc(c.classification)+'</span>'+rec+'</div><div style="color:#667085;margin-top:4px;">ID:'+(c.pageIdentityVerified?'ok':'FAIL')+' • Ready:'+(c.functionalReadinessPassed?'ok':'FAIL')+' • A11y:'+(c.accessibilityScanned?(c.axeViolationsCount+'v'):'skip')+' • Findings:'+esc(c.findingsCount)+'</div>'+diff+'</div></div>';
  }).join('');
  document.getElementById('groupsBody').innerHTML = grps.map(g => '<tr><td><span class="badge '+esc(g.severity)+'">'+esc(g.severity)+'</span></td><td><code>'+esc(g.ruleOrCategory)+'</code></td><td>'+esc(g.occurrencesCount)+'</td><td>'+esc(g.affectedRoutesCount)+'</td><td>'+esc(g.sampleDescription)+(g.sampleSelector ? '<br/><code>'+esc(g.sampleSelector)+'</code>' : '')+'</td></tr>').join('');
  document.getElementById('defectsBody').innerHTML = defs.map(f => '<tr><td><code>'+esc(f.id)+'</code></td><td><span class="badge '+esc(f.severity)+'">'+esc(f.severity)+'</span></td><td>'+esc(f.status)+'</td><td>'+esc(f.category)+'</td><td>'+esc(f.persona)+' / '+esc(f.state)+'</td><td>'+esc(f.route)+'</td><td>'+esc(f.viewport)+'</td><td>'+esc(f.description)+(f.selector ? '<br/><code>'+esc(f.selector)+'</code>' : '')+'</td></tr>').join('');
};
['q','fPersona','fViewport','fModule','fSeverity','fCategory','fState'].forEach(id => document.getElementById(id).addEventListener('input', render));
const setTab = (active) => {
  ['shots','groups','defects'].forEach(t => {
    document.getElementById(t+'View').classList.toggle('hidden', t!==active);
    document.getElementById('tab'+t.charAt(0).toUpperCase()+t.slice(1)).classList.toggle('active', t===active);
  });
};
document.getElementById('tabShots').onclick = () => setTab('shots');
document.getElementById('tabGroups').onclick = () => setTab('groups');
document.getElementById('tabDefects').onclick = () => setTab('defects');
render();
</script>
</body>
</html>`;

  const filePath = path.join(outDir, 'report.html');
  fs.writeFileSync(filePath, html, 'utf8');
  return filePath;
}
