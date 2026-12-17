import { access, readFile, readdir } from 'node:fs/promises';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';
import { spawnSync } from 'node:child_process';
import { buildInputFingerprint, buildStamp } from './build-inputs.mjs';
const root = fileURLToPath(new URL('../', import.meta.url));
const repository = fileURLToPath(new URL('../../../', import.meta.url));
const projects=['packages/source-contract','packages/domain-model','packages/source-runtime','packages/source-host','apps/browser-worker','apps/task-worker','apps/source-runner','apps/api'];
async function missingOutputs(){
  const daemon = process.platform === 'win32' ? 'park-daemon.exe' : 'park-daemon';
  const expected=['apps/web/dist/index.html','assets/runtime/polyfills.js',join('apps/api/dist',daemon)];
  for(const project of projects){
    for(const file of await readdir(join(root,project,'src'),{recursive:true})){
      if(file.endsWith('.ts')&&!file.endsWith('.d.ts'))expected.push(join(project,'dist',file.slice(0,-3)+'.js'));
    }
  }
  const missing=[];
  for(const file of expected){try{await access(join(root,file));}catch{missing.push(file);}}
  return missing;
}
async function currentStamp() {
  try { return (await readFile(join(root, buildStamp), 'utf8')).trim(); }
  catch (error) {
    if (error.code === 'ENOENT') return undefined;
    throw error;
  }
}
const missing=await missingOutputs();
const canCheckInputs = process.platform === 'win32';
const stale = canCheckInputs && await currentStamp() !== await buildInputFingerprint(repository);
if(missing.length || stale){
  console.log(missing.length
    ? 'Build output is incomplete (' + missing.length + ' missing files). Building the application...'
    : 'Build inputs have changed. Building the application...');
  const result=spawnSync(process.execPath,[join(root,'scripts/build.mjs')],{cwd:root,stdio:'inherit',windowsHide:true});
  if(result.error)throw result.error;
  if(result.status!==0)process.exit(result.status??1);
  const remaining=await missingOutputs();
  if(remaining.length)throw Error(`Build output is still missing: ${remaining.join(', ')}`);
  if (canCheckInputs && await currentStamp() !== await buildInputFingerprint(repository)) {
    throw Error('Build inputs changed during the build. Restart after editing finishes.');
  }
}
