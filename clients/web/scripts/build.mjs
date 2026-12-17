import {buildPolyfills} from './build-polyfills.mjs';
import { spawnSync } from 'node:child_process';
import { assertSupportedNode } from './node-version.mjs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import { copyFile, rm, writeFile } from 'node:fs/promises';
import { prepareSharedAssets, repositoryRoot } from './shared-assets.mjs';
import { buildInputFingerprint, buildStamp } from './build-inputs.mjs';

assertSupportedNode();
const root = fileURLToPath(new URL('../', import.meta.url));
const require = createRequire(import.meta.url);

function run(binPath, args) {
  const result = spawnSync(process.execPath, [binPath, ...args], {
    cwd: root,
    stdio: 'inherit',
    windowsHide: true,
  });
  if (result.error) throw result.error;
  if (result.status !== 0) process.exit(result.status ?? 1);
}

const typesOnly = process.argv.includes('--types-only');
const externalDaemon = process.argv.includes('--external-daemon');
const inputFingerprint = !typesOnly && !externalDaemon && process.platform === 'win32'
  ? await buildInputFingerprint(repositoryRoot)
  : undefined;
const projects = [
  'packages/source-contract',
  'packages/domain-model',
  'packages/design-system',
  'packages/source-runtime',
  'packages/source-host',
  'apps/browser-worker',
  'apps/task-worker',
  'apps/source-runner',
  'apps/api',
];

if (!typesOnly) {
  await prepareSharedAssets();
  for (const project of projects) {
    await rm(join(root, project, 'dist'), { recursive: true, force: true });
  }
  await buildPolyfills(join(root, 'assets/runtime/polyfills.js'));
}

for (const project of projects) {
  run(require.resolve('typescript/bin/tsc'), [
    '-b',
    project,
    '--noEmit',
    'false',
    '--force',
    '--pretty',
    'false',
    ...(typesOnly ? ['--emitDeclarationOnly'] : []),
  ]);
}

if (typesOnly) {
  run(require.resolve('typescript/bin/tsc'), ['-b', '--pretty', 'false']);
  process.exit(0);
}

if (!externalDaemon) {
  const compiled = spawnSync('cargo', ['build','--locked','--release','-p','park-daemon','--message-format=json-render-diagnostics'], {
    cwd: root, encoding: 'utf8', windowsHide: true, stdio: ['ignore','pipe','inherit'], maxBuffer: 16 * 1024 * 1024,
  });
  if (compiled.error) throw compiled.error;
  if (compiled.status !== 0) process.exit(compiled.status ?? 1);
  const artifact = compiled.stdout.trim().split('\n').map(line => JSON.parse(line))
    .find(item => item.target?.name === 'park-daemon' && item.executable);
  if (!artifact) throw Error('Missing park-daemon executable');
  await copyFile(artifact.executable, join(root, 'apps/api/dist', process.platform === 'win32' ? 'park-daemon.exe' : 'park-daemon'));
}
run(join(root, 'scripts/source-index.mjs'), []);
const webRequire = createRequire(new URL('../apps/web/package.json', import.meta.url));
run(join(dirname(webRequire.resolve('vite/package.json')), 'bin/vite.js'), ['build', 'apps/web']);
if (inputFingerprint && inputFingerprint === await buildInputFingerprint(repositoryRoot)) {
  await writeFile(join(root, buildStamp), inputFingerprint + '\n');
}
