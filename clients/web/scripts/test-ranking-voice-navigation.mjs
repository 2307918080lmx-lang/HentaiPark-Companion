// Run after pnpm build. Uses an isolated temporary database and a single loopback Chromium.
import assert from 'node:assert/strict';
import {randomUUID} from 'node:crypto';
import {createRequire} from 'node:module';
import {mkdtemp, readFile, rm} from 'node:fs/promises';
import {tmpdir} from 'node:os';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {AppDatabase} from '../apps/api/dist/database.js';
import {SourceCatalog} from '../apps/api/dist/catalog.js';
import {buildApp} from '../apps/api/dist/index.js';
import {validateManifest} from '../packages/source-contract/dist/index.js';

const root=fileURLToPath(new URL('../',import.meta.url)), dist=join(root,'apps/web/dist');
const {chromium}=createRequire(join(root,'apps/browser-worker/package.json'))('playwright');
const data=await mkdtemp(join(tmpdir(),'park-navigation-'));
const db=new AppDatabase(join(data,'fixture.sqlite')), token=randomUUID(), calls=[];
const site='https://fixture.invalid/', url=id=>site+encodeURIComponent(id);
const manifest=(key,category,type,capabilities,extra={})=>({
  apiVersion:2,key,name:key,version:'0.0.1',minAppVersion:'0.16.1',category,type,
  homepage:site,domains:['fixture.invalid'],capabilities,...extra,
});
const ranked={rankings:[{key:'top',label:'Paper board',category:'doujin',metric:'Stars'}]};
const manifests=[
  manifest('paper_board','doujin','comic',{detail:true,chapter:true,rankings:true,search:true},ranked),
  manifest('paper_peer','doujin','comic',{detail:true,chapter:true,search:true}),
  manifest('blue_board','illustration','comic',{detail:true,chapter:true,rankings:true,search:true},{rankings:[{key:'top',label:'Blue board',category:'illustration',metric:'Stars'}]}),
  manifest('paper_meta','doujin','comic',{metadataSearch:true,metadataDetail:true},{metadataOnly:true}),
  manifest('voice_demo','asmr','voice',{detail:true,videos:true,voiceDirectory:true,voiceResource:true},
    {media:{mode:'native',origin:'https://fixture.invalid',domains:['fixture.invalid']}}),
  manifest('paper_novel','novel','novel',{detail:true,textChapter:true}),
];
for (const entry of manifests) validateManifest(entry);
const records=manifests.map(m=>({source:m.key,manifest:m,enabled:true,packagePath:'synthetic-'+m.key}));
const nodes={
  root:[['alpha','directory'],['beta','directory']], alpha:[['a','audio'],['b','audio'],['text','script'],['captions','subtitle']],
  beta:[['a2','audio'],['a3','video'],['nested','directory']],nested:[['deep','audio']],
};
const catalog=new SourceCatalog(db,{registry:{list:()=>records,get:k=>records.find(r=>r.source===k)},invoke:async(m,_path,verb,args)=>{
  calls.push([m.key,verb,args]);
  if(verb==='rankings')return args.queryOptions?[]:{items:[{kind:'work',id:'rank',title:'Paper result',keyword:'Paper & Maps',rank:1}],hasNext:false};
  if(verb==='search'||verb==='metadataSearch')return {items:[{id:'hit',title:'Paper result',url:url('hit'),mediaKind:m.type,category:m.category}],hasNext:false};
  if(verb==='metadataDetail')return {id:args.id,title:'Paper reference',code:'P-42',url:url(args.id)};
  if(verb==='detail')return {id:args.id,title:'Book '+args.id,url:url(args.id),mediaKind:m.type,category:m.category,...(m.type==='voice'
    ? {voiceRoot:{id:'root',name:'Root',type:'directory'}}:{chapters:[{id:'ch1',title:'First'},{id:'ch2',title:'Second'}]})};
  if(verb==='voiceDirectory')return {items:(nodes[args.directoryId]??[]).map(([id,type])=>({id,type,name:id})),hasNext:false};
  if(verb==='videos')return [{label:'Audio',url:url(args.chapterId)+'.wav',format:'wav'}];
  if(verb==='chapter')return {pages:[{url:url('page.png'),width:1,height:1}]};
  if(verb==='textChapter')return {paragraphs:['Paper paragraph']};
  throw Error('Unexpected synthetic operation '+verb);
}});
const now=new Date().toISOString();
for(const m of manifests)db.db.prepare('INSERT INTO source_registry(source,manifest_json,enabled,updated_at) VALUES(?,?,1,?)').run(m.key,JSON.stringify(m),now);
for(const [k,v] of Object.entries({ageConfirmed:true,onboardingCompleted:true,language:'zh-Hans',homeSourceOrder:['paper_peer','paper_board']}))
  db.db.prepare('INSERT OR REPLACE INTO app_settings(key,value_json,updated_at) VALUES(?,?,?)').run(k,JSON.stringify(v),now);
const app=buildApp(db,undefined,{sessionMode:'server',authToken:token,dataDirectory:data,downloadDir:join(data,'downloads'),catalog});
app.get('/*',async(req,rep)=>{
  const name=decodeURIComponent(new URL(req.url,'http://localhost').pathname);
  if(name.startsWith('/api/')||name.includes('..'))return rep.code(404).send();
  const part=name.startsWith('/assets/')?name.slice(1):'index.html';
  try{return rep.type(part.endsWith('.js')?'text/javascript':part.endsWith('.css')?'text/css':'text/html').send(await readFile(join(dist,part)));}
  catch{return rep.code(404).send();}
});
const origin=await app.listen({host:'127.0.0.1',port:0});
let browser;
try {
  browser=await chromium.launch({headless:true,...(process.env.PLAYWRIGHT_EXECUTABLE_PATH?{executablePath:process.env.PLAYWRIGHT_EXECUTABLE_PATH}:{}),args:['--disable-background-networking']});
  const ctx=await browser.newContext({locale:'zh-CN',serviceWorkers:'block'}),page=await ctx.newPage();
  const rate=8000,samples=rate*5, wav=Buffer.alloc(44+samples*2);
  wav.write('RIFF');wav.writeUInt32LE(wav.length-8,4);wav.write('WAVEfmt ',8);wav.writeUInt32LE(16,16);
  wav.writeUInt16LE(1,20);wav.writeUInt16LE(1,22);wav.writeUInt32LE(rate,24);wav.writeUInt32LE(rate*2,28);
  wav.writeUInt16LE(2,32);wav.writeUInt16LE(16,34);wav.write('data',36);wav.writeUInt32LE(samples*2,40);
  await ctx.route('**/*',r=>{
    const u=new URL(r.request().url());if(u.origin!==origin)return r.abort();
    // Only the media authorization/stream is substituted; all navigation and preference requests use the real API.
    if(u.pathname==='/api/v1/media/tokens')return r.fulfill({json:{token:'paper-media',expiresAt:Date.now()+60_000}});
    if(u.pathname==='/api/v1/media/paper-media')return r.fulfill({contentType:'audio/wav',body:wav});
    return r.continue();
  });
  const goto=path=>page.goto(origin+path),btn=(name)=>page.getByRole('button',{name,exact:true}).first();
  const link=(href)=>page.locator('a[href='+JSON.stringify(href)+']').filter({visible:true}).first();
  await goto('/library');await page.locator('input[type=password]').fill(token);await btn('登录').click();await link('/discover').waitFor();
  const board=key=>'/rankings?source='+key+'&board=top',picker=page.getByRole('combobox',{name:'当前分区的搜索站点'});
  const searchLink=()=>page.locator('[aria-label="榜单结果"] article a[href^="/search?"]').first();
  const target=async()=>{await searchLink().waitFor();return new URL(await searchLink().getAttribute('href'),origin).searchParams.get('source');};
  async function pick(v){
    const saved=page.waitForResponse(r=>r.url()===origin+'/api/v1/settings'&&r.request().method()==='PATCH');
    await picker.selectOption(v);assert.equal((await saved).status(),200);
  }
  await goto(board('paper_board'));await picker.waitFor();assert.equal(await target(),null);await pick('paper_peer');assert.equal(await target(),'paper_peer');
  let start=calls.length;await searchLink().click();await link('/work/paper_peer/hit').waitFor();
  assert.deepEqual(calls.slice(start).filter(x=>x[1]==='search').map(x=>x[0]),['paper_peer']);
  // On a cold page, rank rows can arrive before the source registry. Never widen a saved target in that gap.
  const listUrl=u=>u.origin===origin && u.pathname==='/api/v1/sources';
  let release;const paused=new Promise(resolve=>{release=resolve;});
  await ctx.route(listUrl,async route=>{await paused;await route.fulfill({status:503,json:{error:{code:'NETWORK',messageKey:'error.network',retryable:true}}});});
  await goto(board('paper_board'));await page.getByRole('heading',{name:'Paper result'}).waitFor();
  assert.equal(await searchLink().count(),0);release();await btn('重试站点').waitFor();assert.equal(await searchLink().count(),0);
  await ctx.unroute(listUrl);await btn('重试站点').click();assert.equal(await target(),'paper_peer');
  await goto(board('blue_board'));await picker.waitFor();assert.equal(await picker.inputValue(),'');await pick('blue_board');
  await goto(board('paper_board'));await picker.waitFor();assert.equal(await picker.inputValue(),'paper_peer');await pick('$first');assert.equal(await target(),'paper_peer');
  const enabled=value=>{records.find(x=>x.source==='paper_peer').enabled=value;db.db.prepare("UPDATE source_registry SET enabled=? WHERE source='paper_peer'").run(value?1:0);};
  enabled(false);await page.reload();assert.equal(await target(),'paper_board');enabled(true);await page.reload();await picker.waitFor();await pick('paper_peer');
  const codeLink=page.getByRole('link',{name:'用编号搜索'}).first();
  await goto('/work/paper_meta/ref');await codeLink.waitFor();assert.equal(new URL(await codeLink.getAttribute('href'),origin).searchParams.get('source'),'paper_peer');
  enabled(false);await page.reload();await codeLink.waitFor();assert.equal(new URL(await codeLink.getAttribute('href'),origin).searchParams.get('source'),null);
  await goto(board('paper_board'));assert.equal(await target(),null);enabled(true);await page.reload();await picker.waitFor();await pick('');assert.equal(await target(),null);
  await goto(board('blue_board'));await picker.waitFor();assert.equal(await picker.inputValue(),'blue_board');
  console.log('PASS category-specific ranking and metadata destinations, cold reads, disabled source and all-site fallback');

  const work='/work/voice_demo/record', watch='/watch/voice_demo/record/',folder=k=>work+'?directory='+k;
  await goto(work);await link(folder('beta')).click();await link(folder('nested')).click();await link(watch+'deep').click();
  const nav=()=>page.getByRole('navigation',{name:'阅读目录与章节'});
  async function ids(expected) {
    await nav().getByRole('button',{name:'章节目录'}).click();const dlg=page.getByRole('dialog');
    await dlg.getByRole('link',{name:expected[0],exact:true}).waitFor();
    assert.deepEqual(await dlg.getByRole('link').evaluateAll(as=>as.map(a=>decodeURIComponent(new URL(a.href).pathname.split('/').at(-1)))),expected);
    await dlg.getByRole('button',{name:'关闭'}).click();
  }
  await ids(['deep']);await goto(folder('alpha'));await link(watch+'a').click();await page.waitForFunction(()=>document.querySelector('audio')?.duration>=4);
  await page.locator('.media-surface').getByRole('button',{name:'播放',exact:true}).click();await page.waitForFunction(()=>document.querySelector('audio')?.currentTime>.2);
  await ids(['a','b']);const next=nav().getByRole('link',{name:'下一章'});assert.equal(await next.getAttribute('href'),watch+'b');await next.click();
  await nav().getByRole('link',{name:'上一章'}).waitFor();assert.equal(await nav().getByRole('link',{name:'上一章'}).getAttribute('href'),watch+'a');
  assert(await nav().getByRole('button',{name:'下一章'}).isDisabled());
  await goto(folder('beta'));await link(watch+'a2').click();await ids(['a2','a3']);
  db.db.prepare("INSERT INTO chapters(source,work_id,chapter_id,title,sort,node_type,node_metadata_json) VALUES('voice_demo','record','legacy','legacy',0,'audio','{}')").run();
  await goto(watch+'legacy');await ids(['legacy']);
  console.log('PASS playable sibling boundaries, folder isolation, nested folder, unknown parent and WAV clock');

  for(const key of ['paper_board','paper_novel']){
    await goto('/work/'+key+'/ordinary');await page.getByRole('heading',{name:'Book ordinary',exact:true}).first().waitFor();
    const r=await ctx.request.get(origin+'/api/v1/works/'+key+'/ordinary/navigation/ch1'); assert(r.ok());
    const j=await r.json();assert.equal(j.previous,null);assert.equal(j.next.chapterId,'ch2');assert.deepEqual(j.items.map(x=>x.chapterId),['ch1','ch2']);
  }
  console.log('PASS ordinary comic and novel navigation retains order and adjacent chapter');
} finally {
  await browser?.close();await app.close();db.db.close();await rm(data,{recursive:true,force:true});
}
