import fs from 'node:fs';
import net from 'node:net';
import { spawn, execSync } from 'node:child_process';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const PORT = 3001;
const HOST = '127.0.0.1';
const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const frontendDir = path.resolve(__dirname, '../../src/UI/Nexus3PLFrontend');
const viteBin = path.join(frontendDir, 'node_modules', 'vite', 'bin', 'vite.js');

function describePortOwner(port) {
  try {
    if (process.platform === 'win32') {
      const out = execSync(
        `powershell -NoProfile -Command "$c = Get-NetTCPConnection -LocalPort ${port} -State Listen -ErrorAction SilentlyContinue; if ($c) { ($c | Select-Object -ExpandProperty OwningProcess -Unique | ForEach-Object { $p = Get-Process -Id $_ -ErrorAction SilentlyContinue; if ($p) { \\"$($p.ProcessName) (PID $_)\\" } else { \\"PID $_\\" } }) -join ', ' }"`,
        { encoding: 'utf8', stdio: ['ignore', 'pipe', 'ignore'] },
      ).trim();
      return out || 'another local process';
    }
  } catch {
    // Fallback below
  }
  return 'another local process';
}

function checkPortAvailable(host, port) {
  return new Promise((resolve) => {
    const tester = net.createServer();
    tester.once('error', (err) => {
      if (err && err.code === 'EADDRINUSE') {
        resolve(false);
      } else {
        resolve(true);
      }
    });
    tester.once('listening', () => {
      tester.close(() => resolve(true));
    });
    tester.listen(port, host);
  });
}

async function main() {
  if (!fs.existsSync(viteBin)) {
    console.error('');
    console.error('================================================================================');
    console.error(`[Nexus 3PL Frontend] STARTUP FAILED: Vite entry point not found at '${viteBin}'.`);
    console.error("[Nexus 3PL Frontend] Action required: Run 'npm install' in src/UI/Nexus3PLFrontend (or rebuild in Visual Studio) and press F5 again.");
    console.error('================================================================================');
    process.exit(1);
  }

  const isFree = await checkPortAvailable(HOST, PORT);
  if (!isFree) {
    const owner = describePortOwner(PORT);
    console.error('');
    console.error('================================================================================');
    console.error(`[Nexus 3PL Frontend] STARTUP FAILED: Port ${PORT} is already in use by: ${owner}.`);
    console.error('[Nexus 3PL Frontend] Action required: Stop the conflicting process or previous debug session and press F5 again.');
    console.error('================================================================================');
    process.exit(1);
  }

  // VS-F02-R01: Invoke Vite's JS CLI directly via process.execPath (cross-platform, avoids Windows npm.cmd EINVAL)
  const child = spawn(process.execPath, [viteBin, '--host', HOST], {
    cwd: frontendDir,
    stdio: 'inherit',
    shell: false,
  });

  let terminating = false;
  const terminateChild = () => {
    if (terminating || !child || child.exitCode !== null) return;
    terminating = true;
    try {
      child.kill('SIGTERM');
    } catch {
      // Ignore already-exited child
    }
  };

  process.on('SIGINT', () => {
    terminateChild();
  });
  process.on('SIGTERM', () => {
    terminateChild();
  });
  process.on('SIGHUP', () => {
    terminateChild();
  });
  process.on('exit', () => {
    terminateChild();
  });

  child.on('error', (err) => {
    console.error('');
    console.error('================================================================================');
    console.error(`[Nexus 3PL Frontend] STARTUP FAILED: Failed to spawn Vite dev server: ${err.message}`);
    console.error('================================================================================');
    process.exit(1);
  });

  child.on('exit', (code, signal) => {
    if (typeof code === 'number') {
      process.exit(code);
    }
    if (signal) {
      process.exit(0);
    }
    process.exit(1);
  });
}

main();
