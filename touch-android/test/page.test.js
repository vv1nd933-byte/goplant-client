// End-to-end check of the page in Chromium: node touch-android/test/page.test.js
const {chromium}=require('playwright'),net=require('net'),fs=require('fs'),path=require('path'),assert=require('assert'),os=require('os');
const {spawn,execFileSync}=require('child_process');
(async()=>{
 const srv=spawn('node',[path.join(__dirname,'fake-sensor.js')],{env:{...process.env,PORT:'11961'}});let log='';srv.stdout.on('data',d=>log+=d);
 const br=await chromium.launch(),errors=[],shot=async(n,o)=>process.env.SHOT&&pg.screenshot({path:process.env.SHOT+'-'+n+'.png',...o});let pg;
 const set=w=>new Promise((ok,no)=>{const c=net.connect(11962,'127.0.0.1',()=>c.write(w));c.on('data',()=>{}).on('close',ok).on('error',no)});
 try{
 const ctx=await br.newContext({viewport:{width:390,height:844},timezoneId:'Asia/Almaty'});pg=await ctx.newPage();pg.on('pageerror',e=>errors.push(e.message));
 await ctx.route(/^https?:/,r=>r.request().url().startsWith('http://app.test/')?r.fulfill({body:fs.readFileSync(path.join(__dirname,'../assets/index.html')),contentType:'text/html'}):r.abort());
 let s=null,done;const shared=()=>new Promise(ok=>done=ok),tell=(f,a)=>pg.evaluate(([f,a])=>{wiserTcp[f](a)},[f,a]).catch(()=>{});
 // Works like Sensor.java
 await ctx.exposeFunction('nativeMsg',m=>{
  if(m.op==='open'){const old=s,c=s=net.connect(11961,'127.0.0.1');if(old)old.destroy();let up=false;c.on('connect',()=>{up=true;if(c===s)tell('open')}).on('error',()=>{})
   .on('data',d=>c===s&&pg.evaluate(b=>{inbox.push(b)},d.toString('base64')).catch(()=>{})).on('close',()=>{if(c===s){s=null;up?tell('close'):tell('fail','Датчик не отвечает. Подключитесь ещё раз.')}})}
  else if(m.op==='end')done(m);else if(m.op==='send'){if(s)s.write(Buffer.from(m.data,'base64'))}else if(s){const c=s;s=null;c.end()}});
 await ctx.addInitScript(()=>{let files=[];window.inbox=[];const open=()=>{inbox=[];nativeMsg({op:'open'})};window.BumpNative={take:()=>inbox.shift()||'',open,reopen:open,send:data=>nativeMsg({op:'send',data}),close:()=>nativeMsg({op:'close'}),
   fileBegin:n=>{files=[];return BumpNative.fileNext(n)},fileNext:name=>{files.push({name,parts:[]});return true},filePart:b=>{files[files.length-1].parts.push(b);return true},fileEnd:how=>nativeMsg({op:'end',how,files})}});
 const has=(id,re,t=15000)=>pg.waitForFunction(([i,r])=>new RegExp(r).test(document.getElementById(i).textContent),[id,re],{timeout:t}).catch(async()=>{throw new Error(id+' is not '+re+' but '+await pg.textContent('#'+id))});
 const zone=(c,t=8000)=>pg.waitForFunction(c=>document.getElementById('state').className===c,c,{timeout:t}).catch(async()=>{throw new Error('zone is not '+c+' but '+await pg.textContent('#state'))});
 await pg.goto('http://app.test/');assert(await pg.isDisabled('#go'));
 let t=Date.now();await pg.click('#conn');await has('go','Записать',4000);console.log('first spectrum after',Date.now()-t,'ms');await has('info','123456.*24 кГц');assert.match(log,/rx 05020100/);
 await pg.waitForTimeout(4500);const level=parseFloat((await pg.textContent('#state b')).replace(',','.'));assert(level>3.4&&level<4.2,'level '+level); // sqrt(3²+2²) and noise
 await pg.fill('#name','427/1');await pg.click('#go');await zone('good',1000);await has('list','427/1');await pg.waitForTimeout(3000);await zone('good',10);await shot('good');
 await set('worse');t=Date.now();await zone('crit');console.log('growth of 4 times found after',Date.now()-t,'ms');await has('state','раза больше');await pg.waitForTimeout(2000);await shot('grown',{fullPage:true});
 await pg.waitForTimeout(5000);await pg.click('#after');await has('pairMsg','«После»: .*10,0 с');
 await set('calm');await zone('good',12000);
 // the sensor catches up by itself after a stall: no restart
 await set('stall');await zone('late',2500);await zone('good');assert.equal(log.match(/rx 05020100/g).length,1);
 // a lag that stays: the reception starts anew
 await set('slow');await has('log','приём заново',20000);await pg.waitForTimeout(3000);await zone('good');assert.doesNotMatch(await pg.textContent('#info'),/отстаёт/);assert.equal(log.match(/rx 05020100/g).length,2);
 // the sensor is gone for 6 s and comes back; the last spectrum and "before" stay
 await set('away');await has('state','Связь пропала',2000);assert.match(await pg.textContent('#state b'),/мм\/с/);await has('log','связь восстановлена',20000);await zone('good');
 const [{files:[got]}]=await Promise.all([shared(),pg.click('#share')]),dir=fs.mkdtempSync(path.join(os.tmpdir(),'vibro-')),zip=path.join(dir,'a.zip');
 assert.match(got.name,/^Vibro_427_1_.*\.zip$/);fs.writeFileSync(zip,Buffer.concat(got.parts.map(p=>Buffer.from(p,'base64'))));execFileSync('unzip',['-q',zip,'-d',dir]);
 const rec=fs.readFileSync(path.join(dir,fs.readdirSync(dir).find(f=>f.startsWith('zapis')))),sec=(rec.length-34)/8/24000;assert.equal(rec.readUInt32LE(4),24000);assert(sec>25&&sec<=61,'record '+sec);
 assert.match(fs.readFileSync(path.join(dir,'info.csv'),'utf8'),/красная зона[\s\S]*Общий уровень[\s\S]*Ось Z/);assert.equal(fs.readFileSync(path.join(dir,'spektr.csv'),'utf8').split('\r\n').length,1367);
 // both signals go as two .anl files, also after a restart and without the sensor
 const both=async()=>{const [m]=await Promise.all([shared(),pg.click('#pair')]);return m.files.map(f=>({name:f.name,b:Buffer.concat(f.parts.map(p=>Buffer.from(p,'base64')))}))};
 const pair=await both(),power=b=>{const n=(b.length-34)/8;let q=0;for(let i=0;i<n;i++)q+=b.readInt16LE(34+(n+i)*2)**2;return Math.sqrt(q/n)}; // axis Y
 assert.deepEqual(pair.map(f=>f.name.replace(/ \d{4}-.*\.anl$/,'')),['427_1 do','427_1 posle']);for(const f of pair){assert.equal(f.b.readUInt32LE(4),24000);assert(Math.abs(f.b.readFloatLE(8)-.046)<1e-6);assert.equal((f.b.length-34)%8,0)}
 const secs=pair.map(f=>(f.b.length-34)/8/24000);assert(secs[0]>4&&secs[0]<=10.1&&secs[1]>=10&&secs[1]<=10.1,'signals of '+secs);assert(power(pair[1].b)>2*power(pair[0].b));await shot('pair');
 // limits and scale are kept, "before" is kept without the sensor and deleted by the second tap
 await pg.click('summary');const red=pg.getByLabel('Красная: Огибающая');await red.fill('1,5');await red.blur();assert.equal(await pg.getByLabel('Жёлтая: Огибающая').inputValue(),'1,5');
 await pg.getByLabel('Масштаб по вертикали: Спектр, мм/с СКЗ').fill('150');
 await pg.click('#conn');await has('state','Нет датчика');await pg.reload();await has('list','427/1');assert.equal(await pg.getByLabel('Масштаб по вертикали: Спектр, мм/с СКЗ').inputValue(),'150');assert.equal(await red.inputValue(),'1,5');
 await pg.selectOption('#list',{index:1});const later=await both();assert(later.length===2&&later.every((f,i)=>f.b.equals(pair[i].b)));assert(await pg.isDisabled('#after'));
 await pg.evaluate(()=>{const l=JSON.parse(localStorage.vm_before);delete l[0].sec;delete l[0].after;localStorage.vm_before=JSON.stringify(l)});await pg.reload();await pg.selectOption('#list',{index:1});await has('pairMsg','не сохранён');assert(await pg.isDisabled('#pair')); // recorded by 2.0
 await pg.click('#remove');await has('list','427/1');await pg.click('#remove');assert.equal(await pg.textContent('#list'),'ни с чем');
 await pg.click('#demo');await zone('good',9000);await zone('crit',20000);await pg.click('#demo');assert.equal(await pg.textContent('#list'),'ни с чем');
 assert.equal(await pg.evaluate(()=>document.documentElement.scrollWidth>innerWidth),false);assert.deepEqual(errors,[]);console.log('OK');
 }finally{srv.kill();await br.close()}
})().catch(e=>{console.error(e);process.exit(1)});
