// End-to-end check of the page in Chromium: node bump-android/test/page.test.js
// The app's socket bridge is replaced by a Node socket, the sensor by fake-sensor.js.
const {chromium}=require('playwright'),net=require('net'),fs=require('fs'),path=require('path'),assert=require('assert'),os=require('os');
const {spawn,execFileSync}=require('child_process');
(async()=>{
 const env={...process.env,PORT:'11951',PERIOD:'2.9'},srv=spawn('node',[path.join(__dirname,'fake-sensor.js')],{env});let log='';srv.stdout.on('data',d=>log+=d);
 const br=await chromium.launch(),errors=[];
 try{
 const ctx=await br.newContext({viewport:{width:390,height:844},acceptDownloads:true,timezoneId:'Asia/Almaty'}),pg=await ctx.newPage();
 pg.on('pageerror',e=>errors.push(e.message));pg.on('dialog',d=>d.accept());
 await ctx.route(/^https?:/,r=>r.request().url().startsWith('http://app.test/')?r.fulfill({body:fs.readFileSync(path.join(__dirname,'../assets/index.html')),contentType:'text/html'}):r.abort());
 let s=null,done;const shared=new Promise(ok=>done=ok);
 await ctx.exposeFunction('nativeMsg',m=>{
  if(m.op==='open'){if(s)s.destroy();s=net.connect(11951,'127.0.0.1');s.on('error',()=>{});s.on('data',d=>pg.evaluate(b=>{inbox.push(b)},d.toString('base64')).catch(()=>{}));pg.evaluate(()=>wiserTcp.open())}
  else if(m.op==='end')done(m)
  else if(m.op==='send')s.write(Buffer.from(m.data,'base64'));else s.destroy()});
 await ctx.addInitScript(()=>{let parts=[],name='';window.inbox=[];window.BumpNative={take:()=>inbox.shift()||'',open:()=>nativeMsg({op:'open'}),send:data=>nativeMsg({op:'send',data}),close:()=>nativeMsg({op:'close'}),reopen:()=>{inbox=[];nativeMsg({op:'open'})},
   fileBegin:n=>{name=n;parts=[];return true},filePart:b=>{parts.push(b);return true},fileEnd:how=>nativeMsg({op:'end',how,name,parts})}});
 const text=id=>pg.textContent('#'+id),has=(id,re,t=30000)=>pg.waitForFunction(([i,r])=>new RegExp(r).test(document.getElementById(i).textContent),[id,re],{timeout:t});
 await pg.goto('http://app.test/');
 await pg.click('#bcConn');await has('bcInfo','123456');assert.match(await text('bcInfo'),/±15,1 g/);
 // the live signal starts by itself; strikes are judged one after another and nothing is saved
 await has('blHit','51 %');assert.match(await text('blHit'),/запас есть/);
 await has('blF','6[01],');
 const px=await pg.evaluate(()=>{const c=document.getElementById('blS'),d=c.getContext('2d').getImageData(0,0,c.width,c.height).data;let n=0;for(let i=3;i<d.length;i+=4)if(d[i])n++;return n});assert(px>500,'empty spectrum');
 await has('blHit','ПРОБИЛ');assert.match(await text('blHit'),/примерно в 2,\d раза слабее/);
 if(process.env.SHOT)await pg.screenshot({path:process.env.SHOT+'-live.png',fullPage:true});
 await pg.waitForTimeout(500);assert.match(await text('baText'),/Пока нет/);
 await pg.click('#blGo');assert.equal(await pg.isVisible('#blBox'),false);await pg.waitForTimeout(200);assert.match(log,/rx 02000000/);await pg.click('#blGo');
 for(const t of['до 2000 Гц','до 10000 Гц','до 500 Гц']){await pg.click('#blRange');assert.equal(await text('blRange'),t);await pg.waitForTimeout(400)}
 await pg.click('#blScale');await pg.waitForTimeout(300);if(process.env.SHOT)await pg.screenshot({path:process.env.SHOT+'-auto.png'});await pg.click('#blScale');
 // point 2: a full record of 20 s; then point 5: two short ones, ended by hand
 const go=()=>pg.click('#bpGo'),pick=p=>pg.click('#bPic button[data-p="'+p+'"]');
 await pick(2);await go();await has('bpGo','Закончить, 3 из 20');await has('bpMsg','Точка 2, замер 1 записан: 20 с, [67] ударов. Предел пробил');
 // the signal stops, the chart of the record is shown and nothing starts by itself
 assert.equal(await text('blGo'),'Смотреть сигнал');assert.equal(await pg.isVisible('#blBox'),false);await has('bvT','Точка 2, замер 1: 20 с');
 if(process.env.SHOT)await pg.screenshot({path:process.env.SHOT+'-done.png'});
 const rx=log;await pg.waitForTimeout(1500);assert.equal(log,rx);assert(log.trim().endsWith('02000000'));assert.match(await text('baText'),/замеров: 1,/);
 await pick(5);for(const n of[1,2]){await go();await has('bpGo','Закончить, [2-9]');await has('bpMsg',n>1?'запись, 1 удар\\.':'запись, 2 удара');await go();await has('bpMsg','Точка 5, замер '+n+' записан')}
 await go();await pg.waitForTimeout(300);await go();await has('bpMsg','короче секунды');
 await pg.click('#bpSlots button:nth-child(1)');await has('bvF','60,');await has('bvT','2 удара');
 if(process.env.SHOT)await pg.screenshot({path:process.env.SHOT+'-rec.png',fullPage:true});
 // records survive a restart; one is deleted
 await pg.reload();await has('baText','замеров: 3, точек: 2');await pick(5);
 await pg.click('#bpSlots button:nth-child(1)');await pg.waitForSelector('#bpView:not(.hidden)');await pg.click('#bvDel');await has('baText','замеров: 2');
 await pg.fill('#bName','Насос 3/1');
 await pg.click('#baShare');const got=await shared,dir=fs.mkdtempSync(path.join(os.tmpdir(),'bump-')),zip=path.join(dir,'a.zip');
 fs.writeFileSync(zip,Buffer.concat(got.parts.map(p=>Buffer.from(p,'base64'))));assert.equal(got.how,'share');assert.match(got.name,/^BumpTest_Насос 3_1_\d{4}-\d\d-\d\d\.zip$/);
 execFileSync('unzip',['-q',zip,'-d',dir]);const files=fs.readdirSync(dir).filter(f=>f.endsWith('.anl')).sort();
 assert.deepEqual(files.map(f=>f.slice(0,4)),['P2-1','P5-2']);
 for(const f of files){const b=fs.readFileSync(path.join(dir,f)),N=(b.length-34)/8;
  if(f.startsWith('P2'))assert.equal(N,960000);else assert(N>48000&&N%256===0,'length '+N);
  assert.deepEqual([b[0],b[1],b.readUInt16LE(2),b.readUInt32LE(4),+b.readFloatLE(8).toFixed(4),b.readFloatLE(12),b.readUInt16LE(16),b.readInt32LE(26),b.readInt16LE(30),b.readInt16LE(32)],[102,102,4,48000,.046,100,1,-1,-1,-100]);
  assert.equal(new Date(b.readDoubleLE(18)*1000).toISOString().slice(0,19).replace('T',' ').replace(/:/g,'-'),f.slice(5,24)); // Asia/Almaty wall time
  let jumps=0;for(let i=1;i<N;i++)if((b.readInt16LE(34+(3*N+i)*2)-b.readInt16LE(34+(3*N+i-1)*2)+1000)%1000!==1)jumps++;assert.equal(jumps,0,'lost samples')}
 assert.match(fs.readFileSync(path.join(dir,'info.csv'),'utf8'),/"P2-1 .*"2";"1";[^;]*;"20,0";"[67]";"[12]"/);
 await pg.click('#baNew');await has('baText','Пока нет');
 // demo never touches real strikes
 await pg.click('#bcDemo');await pg.click('#bpGo');await has('bpGo','Закончить, 2');await has('bpMsg','запись, 1 удар');await pg.click('#bpGo');await has('baText','замеров: 1.*демо');assert.equal(await text('bpGo'),'Начать сбор');await pg.click('#bcDemo');await has('baText','Пока нет');
 assert.equal(await pg.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);
 assert.match(log,/rx 05000100/);assert.match(log,/rx 02000000/);assert.deepEqual(errors,[]);
 if(process.env.KEEP)fs.cpSync(dir,process.env.KEEP,{recursive:true});
 console.log('OK');
 }finally{srv.kill();await br.close()}
})().catch(e=>{console.error(e);process.exit(1)});
