// Slow Wi-Fi: end-to-end check of the page in Chromium: node bump-android/test/slow.test.js
// The app's socket bridge is replaced by a Node socket, the sensor by fake-sensor.js.
const {chromium}=require('playwright'),net=require('net'),fs=require('fs'),path=require('path'),assert=require('assert'),os=require('os');
const {spawn,execFileSync}=require('child_process');
(async()=>{
 const env={...process.env,PORT:'11952',PERIOD:'2.9',LINK:'300000'},srv=spawn('node',[path.join(__dirname,'fake-sensor.js')],{env});let log='';srv.stdout.on('data',d=>log+=d);
 const br=await chromium.launch(),errors=[];
 try{
 const ctx=await br.newContext({viewport:{width:390,height:844},acceptDownloads:true,timezoneId:'Asia/Almaty'}),pg=await ctx.newPage();
 pg.on('pageerror',e=>errors.push(e.message));pg.on('dialog',d=>d.accept());
 await ctx.route(/^https?:/,r=>r.request().url().startsWith('http://app.test/')?r.fulfill({body:fs.readFileSync(path.join(__dirname,'../assets/index.html')),contentType:'text/html'}):r.abort());
 let s=null,done;const shared=new Promise(ok=>done=ok);
 await ctx.exposeFunction('nativeMsg',m=>{
  if(m.op==='open'){if(s)s.destroy();s=net.connect(11952,'127.0.0.1');s.on('error',()=>{});s.on('data',d=>pg.evaluate(b=>{inbox.push(b)},d.toString('base64')).catch(()=>{}));pg.evaluate(()=>wiserTcp.open())}
  else if(m.op==='end')done(m)
  else if(m.op==='send')s.write(Buffer.from(m.data,'base64'));else s.destroy()});
 await ctx.addInitScript(()=>{let parts=[],name='';window.inbox=[];window.BumpNative={take:()=>inbox.shift()||'',open:()=>nativeMsg({op:'open'}),send:data=>nativeMsg({op:'send',data}),close:()=>nativeMsg({op:'close'}),reopen:()=>{inbox=[];nativeMsg({op:'open'})},
   fileBegin:n=>{name=n;parts=[];return true},filePart:b=>{parts.push(b);return true},fileEnd:how=>nativeMsg({op:'end',how,name,parts})}});
 const text=id=>pg.textContent('#'+id),has=(id,re,t=30000)=>pg.waitForFunction(([i,r])=>new RegExp(r).test(document.getElementById(i).textContent),[id,re],{timeout:t});
 await pg.goto('http://app.test/');
 await pg.click('#bcConn');await has('bcInfo','123456');assert.match(await text('bcInfo'),/±15,1 g/);
 // The link carries 300 kB/s, 48 kHz needs 386: the page must notice it, drop the queue and go on at 24 kHz without a delay.
 await has('bpMsg','Перешёл на 24 кГц');await has('bcRate','24 кГц');await pg.waitForTimeout(6000);
 assert.doesNotMatch(await text('blLag'),/отстаёт/);assert.match(await text('bcInfo'),/Доходит данных(9[6-9]|100) %/);
 await has('blHit','ПРОБИЛ|%');await pg.click('#bpGo');await has('bpGo','Закончить, 7');await pg.click('#bpGo');await has('bpMsg','записан: [78] с, [23] удара');
 await pg.click('#bpSlots button:nth-child(1)');await has('bvF','60,');await has('bvT','[78] с');
 await pg.click('#baShare');const got=await shared,dir=fs.mkdtempSync(path.join(os.tmpdir(),'bump-')),zip=path.join(dir,'a.zip');
 fs.writeFileSync(zip,Buffer.concat(got.parts.map(p=>Buffer.from(p,'base64'))));execFileSync('unzip',['-q',zip,'-d',dir]);
 const b=fs.readFileSync(path.join(dir,fs.readdirSync(dir).find(f=>f.endsWith('.anl')))),N=(b.length-34)/8;assert.equal(b.readUInt32LE(4),24000);
 let jumps=0;for(let i=1;i<N;i++)if((b.readInt16LE(34+(3*N+i)*2)-b.readInt16LE(34+(3*N+i-1)*2)+1000)%1000!==1)jumps++;assert.equal(jumps,0,'lost samples');
 assert.match(log,/rx 05020100/);assert.deepEqual(errors,[]);console.log('OK');
 }finally{srv.kill();await br.close()}
})().catch(e=>{console.error(e);process.exit(1)});
