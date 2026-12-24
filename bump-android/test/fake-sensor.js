// Fake WiSER 3X for tests: same handshake and frames as the real sensor (protocol v3), with a strike every PERIOD seconds.
// Strike peaks on the Z axis, in parts of the sensor limit, repeat in a circle. "double" strikes bounce after 100 ms.
const net=require('net');
const RATES=[48000,32000,24000],LINK=+process.env.LINK||0; // LINK: bytes a second the connection can carry, the rest waits in a queue
const PERIOD=+process.env.PERIOD||3.2,PORT=+process.env.PORT||11050;
const PEAKS=(process.env.PEAKS||'0.5,1.4,0.5d,0.45,0.55').split(',').map(s=>({a:parseFloat(s)*32768,double:s.endsWith('d')}));
const frame=(c,p=Buffer.alloc(0))=>{const h=Buffer.alloc(4);h.writeUInt16LE(c,0);h.writeUInt16LE(p.length,2);return Buffer.concat([h,p])};
const f32=v=>{const b=Buffer.alloc(4);b.writeFloatLE(v);return b};
const wrap=v=>((Math.round(v)+32768)%65536+65536)%65536-32768;
const pulse=t=>t>=0&&t<.003?Math.sin(Math.PI*t/.003):0;
let count=0;
function value(s){ // strike value at s seconds from the start of recording, as a part of its peak
 const k=Math.floor((s-1)/PERIOD);if(k<0)return 0;const p=PEAKS[(k+count)%PEAKS.length],t=s-1-k*PERIOD;
 return p.a*(pulse(t)+(p.double?.8*pulse(t-.1):0)+(t>.003?.2*Math.exp(-6*t)*Math.sin(2*Math.PI*60*t):0))}
net.createServer(c=>{
 let RATE=48000,queue=Buffer.alloc(0),on=false,n=0,t0=0,buf=Buffer.alloc(0),hello=false;c.setNoDelay(true);c.on('error',()=>{});c.write(Buffer.from([5]));
 c.on('data',d=>{console.log('rx',d.toString('hex'));buf=Buffer.concat([buf,d]);
  while(buf.length){
   if(!hello){if(buf[0]!==5)return c.destroy();hello=true;buf=buf.subarray(1);
    const id=Buffer.alloc(6);id.writeUInt32LE(123456,0);c.write(Buffer.concat([frame(4,Buffer.from([3])),frame(5,id),frame(7,Buffer.from([0x42,0x0e])),frame(9,f32(.046))]));continue}
   if(buf.length<4)break;
   if(buf[0]===5){RATE=RATES[buf[1]];on=true;n=0;t0=Date.now()}else if(buf[0]===2){if(on)count+=Math.max(0,Math.floor((n/RATE-1)/PERIOD)+1);on=false}
   buf=buf.subarray(4)}});
 const iv=setInterval(()=>{const out=[queue];
  while(on&&n<(Date.now()-t0)/1000*RATE){const p=Buffer.alloc(2048);for(let i=0;i<256;i++){const v=value((n+i)/RATE),r=()=>Math.random()*20-10;
   p.writeInt16LE(wrap(.4*v+r()),i*4);p.writeInt16LE(wrap(.2*v+r()),i*4+2);p.writeInt16LE((n+i)%1000,1024+i*4);p.writeInt16LE(wrap(v+300+r()),1024+i*4+2)}
   n+=256;out.push(frame(1,p))}
  queue=Buffer.concat(out);const m=LINK?Math.min(queue.length,LINK*.02):queue.length;if(m)c.write(queue.subarray(0,m));queue=queue.subarray(m)},20);
 c.on('close',()=>clearInterval(iv));
}).listen(PORT,process.env.HOST||'127.0.0.1',()=>console.log('fake WiSER 3X on '+PORT));
