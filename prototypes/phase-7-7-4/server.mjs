import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const PORT = Number(process.env.PROTOTYPE_PORT || 4180);
const HOST = '127.0.0.1';

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.mjs': 'text/javascript; charset=utf-8',
  '.json': 'application/json; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
  '.jpg': 'image/jpeg',
  '.jpeg': 'image/jpeg',
  '.webp': 'image/webp',
  '.woff2': 'font/woff2',
  '.ico': 'image/x-icon',
};

const server = http.createServer((req, res) => {
  const urlPath = (req.url || '/').split('?')[0];
  let safeRel = decodeURIComponent(urlPath).replace(/^\/+/, '');
  if (!safeRel || safeRel.endsWith('/')) {
    safeRel = path.join(safeRel, 'index.html');
  }
  const fullPath = path.resolve(__dirname, safeRel);
  if (!fullPath.startsWith(__dirname)) {
    res.writeHead(403, { 'Content-Type': 'text/plain; charset=utf-8' });
    res.end('Forbidden');
    return;
  }

  let target = fullPath;
  if (fs.existsSync(target) && fs.statSync(target).isDirectory()) {
    target = path.join(target, 'index.html');
  }
  if (!fs.existsSync(target)) {
    res.writeHead(404, { 'Content-Type': 'text/plain; charset=utf-8' });
    res.end('Not Found');
    return;
  }

  const ext = path.extname(target).toLowerCase();
  res.writeHead(200, {
    'Content-Type': MIME[ext] || 'application/octet-stream',
    'Cache-Control': 'no-cache',
  });
  fs.createReadStream(target).pipe(res);
});

server.listen(PORT, HOST, () => {
  console.log('');
  console.log('==============================================================');
  console.log(' Nexus3PL — Phase 7.7.4 Interactive Design Prototypes Ready');
  console.log('==============================================================');
  console.log(` Comparison Launcher : http://${HOST}:${PORT}/`);
  console.log(` Concept A (Modern)  : http://${HOST}:${PORT}/concept-a/`);
  console.log(` Concept B (Minimal) : http://${HOST}:${PORT}/concept-b/`);
  console.log(` Concept C (Ops)     : http://${HOST}:${PORT}/concept-c/`);
  console.log(` Concept D (Nexus)   : http://${HOST}:${PORT}/concept-d/`);
  console.log(' Press Ctrl+C to stop this isolated prototype server.');
  console.log('==============================================================');
});
