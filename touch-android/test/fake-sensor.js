// Fake WiSER 3X (protocol v3) for the contact test. What it "hears" is set by a word sent to PORT+1:
// quiet, turn, rub, knock (one blow while turning), stall (the connection hangs for 1.5 s, then sends everything at once).
const net=require('net');
const RATES=[48000,32000,24000],PORT=+process.env.PORT||11050,HOST=process.env.HOST||'127.0.0.1';
let mode='quiet',knockAt=-1,stallTill=0;
net.createServer(c=>c.on('error',()=>{}).on('data',d=>{const w=d.toString().trim();console.log('set',w);
 if(w==='knock')knockAt=Date.now();else if(w==='stall')stallTill=Date.now()+1500;else mode=w;c.end('ok')})).listen(PORT+1,HOST);
const frame=(c,p=Buffer.alloc(0))=>{const h=Buffer.alloc(4);h.writeUInt16LE(c,0);h.writeUInt16LE(p.length,2);return Buffer.concat([h,p])};
net.createServer(c=>{
 let rate=48000,on=false,n=0,t0=0,buf=Buffer.alloc(0),hello=false,late=[];c.setNoDelay(true);c.on('error',()=>{});c.write(Buffer.from([5]));
 c.on('data',d=>{console.log('rx',d.toString('hex'));buf=Buffer.concat([buf,d]);
  if(!hello&&buf.length){if(buf[0]!==5)return c.destroy();hello=true;buf=buf.subarray(1);
   const id=Buffer.alloc(6),cal=Buffer.alloc(4);id.writeUInt32LE(123456,0);cal.writeFloatLE(.046);c.write(Buffer.concat([frame(4,Buffer.from([3])),frame(5,id),frame(7,Buffer.from([0x42,0x0e])),frame(9,cal)]))}
  for(;buf.length>=4;buf=buf.subarray(4)){if(buf[0]===5){rate=RATES[buf[1]];on=true;n=0;t0=Date.now()}else if(buf[0]===2)on=false}});
 const iv=setInterval(()=>{
  while(on&&n<(Date.now()-t0)/1000*rate){const p=Buffer.alloc(2048),a=6+(mode==='quiet'?0:20)+(mode==='rub'?300:0),r=()=>(Math.random()*2-1)*a;
   for(let i=0;i<256;i++){const q=(t0-knockAt)/1000+(n+i)/rate,k=knockAt>0&&q>=0&&q<1?5000*Math.exp(-q/.03)*Math.sin(2*Math.PI*1800*q):0;
    p.writeInt16LE(Math.round(r()+k*.5),i*4);p.writeInt16LE(Math.round(r()+k*.4),i*4+2);p.writeInt16LE((n+i)%1000,1024+i*4);p.writeInt16LE(Math.round(2000+r()+k),1024+i*4+2)}
   n+=256;late.push(frame(1,p))}
  if(Date.now()>stallTill&&late.length){c.write(Buffer.concat(late));late=[]}},20);
 c.on('close',()=>clearInterval(iv));
}).listen(PORT,HOST,()=>console.log('fake WiSER 3X on '+PORT));
