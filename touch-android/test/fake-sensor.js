// Fake WiSER 3X (protocol v3) on a pump at 450 rpm. A word sent to PORT+1 changes it:
// calm, worse (4 times stronger), stall (sends nothing for 3 s, then everything at once), slow (the lag grows and stays), away (gone for 6 s).
const net=require('net');
const RATES=[48000,32000,24000],PORT=+process.env.PORT||11050,HOST=process.env.HOST||'127.0.0.1',links=new Set();
let k=1,stallTill=0,awayTill=0,slow=false;
net.createServer(c=>c.on('error',()=>{}).on('data',d=>{const w=d.toString().trim();console.log('set',w);
 if(w==='stall')stallTill=Date.now()+3000;else if(w==='slow')slow=true;else if(w==='away'){awayTill=Date.now()+6000;links.forEach(l=>l.destroy())}else k=w==='worse'?4:1;c.end('ok')})).listen(PORT+1,HOST);
const frame=(c,p=Buffer.alloc(0))=>{const h=Buffer.alloc(4);h.writeUInt16LE(c,0);h.writeUInt16LE(p.length,2);return Buffer.concat([h,p])};
net.createServer(c=>{
 if(Date.now()<awayTill)return c.destroy();
 let rate=48000,on=false,n=0,t0=0,buf=Buffer.alloc(0),hello=false,late=[];links.add(c);c.setNoDelay(true);c.on('error',()=>{});c.write(Buffer.from([5]));
 c.on('data',d=>{console.log('rx',d.toString('hex'));buf=Buffer.concat([buf,d]);
  if(!hello&&buf.length){if(buf[0]!==5)return c.destroy();hello=true;buf=buf.subarray(1);
   const id=Buffer.alloc(6),cal=Buffer.alloc(4);id.writeUInt32LE(123456,0);cal.writeFloatLE(.046);c.write(Buffer.concat([frame(4,Buffer.from([3])),frame(5,id),frame(7,Buffer.from([0x42,0x0e])),frame(9,cal)]))}
  for(;buf.length>=4;buf=buf.subarray(4)){if(buf[0]===5){rate=RATES[buf[1]];on=true;n=0;t0=Date.now()}else if(buf[0]===2){on=false;late=[];slow=false}}}); // Stop drops the queue
 const iv=setInterval(()=>{
  while(on&&n<(Date.now()-t0)/1000*rate){const p=Buffer.alloc(2048),r=()=>(Math.random()*2-1)*400*k;
   for(let i=0;i<256;i++){const s=2*Math.PI*7.5*(n+i)/rate,hum=k*44.3*(Math.sin(s)+10/3*Math.sin(5*s)); // 3 and 2 mm/s
    p.writeInt16LE(Math.round(r()+hum),i*4);p.writeInt16LE(Math.round(r()),i*4+2);p.writeInt16LE((n+i)%1000,1024+i*4);p.writeInt16LE(Math.round(2000+r()),1024+i*4+2)}
   n+=256;late.push(frame(1,p))}
  if(Date.now()>stallTill&&late.length)c.write(Buffer.concat(late.splice(0,slow?1:1e9)))},20);
 c.on('close',()=>{links.delete(c);clearInterval(iv)});
}).listen(PORT,HOST,()=>console.log('fake WiSER 3X on '+PORT));
