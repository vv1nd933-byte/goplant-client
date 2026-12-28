// End-to-end check of the page in Chromium: node touch-android/test/page.test.js
const {chromium}=require('playwright'),net=require('net'),fs=require('fs'),path=require('path'),assert=require('assert'),os=require('os');
const {spawn,execFileSync}=require('child_process');
(async()=>{
 const srv=spawn('node',[path.join(__dirname,'fake-sensor.js')],{env:{...process.env,PORT:'11961'}});let log='';srv.stdout.on('data',d=>log+=d);
 const br=await chromium.launch(),errors=[],shot=async n=>process.env.SHOT&&pg.screenshot({path:process.env.SHOT+'-'+n+'.png'});let pg;
 const set=w=>new Promise((ok,no)=>{const c=net.connect(11962,'127.0.0.1',()=>c.write(w));c.on('data',()=>{}).on('close',ok).on('error',no)});
 try{
 const ctx=await br.newContext({viewport:{width:390,height:844},timezoneId:'Asia/Almaty'});pg=await ctx.newPage();pg.on('pageerror',e=>errors.push(e.message));
 await ctx.route(/^https?:/,r=>r.request().url().startsWith('http://app.test/')?r.fulfill({body:fs.readFileSync(path.join(__dirname,'../assets/index.html')),contentType:'text/html'}):r.abort());
 let s=null,done;const shared=new Promise(ok=>done=ok);
 await ctx.exposeFunction('nativeMsg',m=>{
  if(m.op==='open'){if(s)s.destroy();const c=s=net.connect(11961,'127.0.0.1');c.on('error',()=>{}).on('data',d=>c===s&&pg.evaluate(b=>{inbox.push(b)},d.toString('base64')).catch(()=>{}));pg.evaluate(()=>wiserTcp.open())}
  else if(m.op==='end')done(m);else if(m.op==='send')s.write(Buffer.from(m.data,'base64'));else s.destroy()});
 await ctx.addInitScript(()=>{let parts=[],name='';window.inbox=[];window.BumpNative={take:()=>inbox.shift()||'',open:()=>nativeMsg({op:'open'}),send:data=>nativeMsg({op:'send',data}),close:()=>nativeMsg({op:'close'}),reopen:()=>{inbox=[];nativeMsg({op:'open'})},
   fileBegin:n=>{name=n;parts=[];return true},filePart:b=>{parts.push(b);return true},fileEnd:how=>nativeMsg({op:'end',how,name,parts})}});
 const has=(id,re,t=15000)=>pg.waitForFunction(([i,r])=>new RegExp(r).test(document.getElementById(i).textContent),[id,re],{timeout:t}).catch(async e=>{throw new Error(id+' is not '+re+' but '+await pg.textContent('#'+id))});
 const state=(re,t)=>has('state',re,t),go=()=>pg.click('#go');
 await pg.goto('http://app.test/');assert(await pg.isDisabled('#go'));
 await pg.click('#conn');await has('info','123456.*24 кГц');await state('Готов');assert.match(log,/rx 05020100/);
 await go();await state('Тишина');await state('Крутите вал');await set('turn');await go();await state('Запоминаю фон');
 await state('Чисто',25000);await pg.waitForTimeout(1500);await shot('clean');
 await set('knock');await state('Стук');await state('Чисто');
 await set('rub');const t=Date.now();await state('КАСАНИЕ',2500);console.log('contact shown after',Date.now()-t,'ms');await pg.waitForTimeout(700);await shot('touch');
 // still rubbing: the check must fail; then clean; then with the shaft at rest it must not count
 await go();await pg.waitForTimeout(1500);await go();await state('ЗАДЕВАЕТ');await set('turn');await go();
 await go();await pg.waitForTimeout(11000);await go();await state('ЧИСТО');await shot('good');await go();
 await set('quiet');await state('Вал стоит');await go();await pg.waitForTimeout(10500);await go();await state('НЕ ЗАСЧИТАНО.*стоял');await go();
 // a late signal is dropped, not shown as the present one
 await set('turn');await state('Чисто');await set('stall');await state('Нет данных',1450);await has('info','отставал: 1 раз');await state('Чисто');
 await pg.fill('#gap','1');await pg.fill('#pitch','3');await has('turns','0,33 оборота, это 2,0 грани');
 await pg.fill('#name','427/1');await pg.click('#share');const got=await shared,dir=fs.mkdtempSync(path.join(os.tmpdir(),'touch-')),zip=path.join(dir,'a.zip');
 assert.match(got.name,/^Kasanie_427_1_.*\.zip$/);fs.writeFileSync(zip,Buffer.concat(got.parts.map(p=>Buffer.from(p,'base64'))));execFileSync('unzip',['-q',zip,'-d',dir]);
 const len=k=>{const f=fs.readdirSync(dir).find(f=>f.startsWith(k)),b=fs.readFileSync(path.join(dir,f));assert.equal(b.readUInt32LE(4),24000);return(b.length-34)/8/24000};
 assert(Math.abs(len('fon')-25)<2,'background '+len('fon'));assert(len('kontrol')>20&&len('kontrol')<=61,'control '+len('kontrol'));assert.match(fs.readFileSync(path.join(dir,'info.csv'),'utf8'),/касание[\s\S]*проверка: чисто[\s\S]*5000-10000/);
 // a lost sensor must never look like a clean result
 srv.kill();await state('Нет данных|Нет датчика',6000);
 assert.equal(await pg.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);assert.deepEqual(errors,[]);console.log('OK');
 }finally{srv.kill();await br.close()}
})().catch(e=>{console.error(e);process.exit(1)});
