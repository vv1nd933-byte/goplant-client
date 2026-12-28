// The Windows detector must give the same states as the Android one: node touch-windows/tests/compare.js path/to/Check.dll
const fs=require('fs'),os=require('os'),path=require('path'),assert=require('assert'),{execFileSync}=require('child_process');
const page=fs.readFileSync(path.join(__dirname,'../../touch-android/assets/index.html'),'utf8');
const D=new Function(page.match(/\/\/ <detector>([\s\S]*?)\/\/ <\/detector>/)[1]+';return{Levels,background,Contact}')();
let seed=1;const rnd=()=>{seed=(seed*1103515245+12345)%2147483648;return seed/1073741824-1};
const knock=(at,a,f,tau)=>t=>t>=at&&t<at+1?a*Math.exp(-(t-at)/tau)*Math.sin(2*Math.PI*f*(t-at)):0;
const rub=(at,len,a)=>t=>t>at&&t<at+len?a*rnd()*Math.sin(Math.PI*(t-at)/len):0;
const sounds=[knock(28,300,1800,.03),knock(31,30000,1500,.1),knock(34,9000,6000,.2),rub(38,.15,150),rub(42,.15,150),rub(45,.15,150),rub(50,.6,120),rub(54,2,60),knock(58,20000,1800,.03),rub(58.2,2,80)];
for(const rate of[24000,48000]){
 const n=66*rate,c=[0,1,2].map(()=>new Int16Array(n));
 for(let i=0;i<n;i++){const t=i/rate,turn=t<5||t>62?0:15*(1+.3*Math.sin(2.5*t)),e=sounds.reduce((s,f)=>s+f(t),0);for(let k=0;k<3;k++)c[k][i]=1200+rnd()*6+turn*rnd()+e*[.4,.6,1][k]} // the array wraps like the sensor
 const run=(a,b)=>{const out=[],l=new D.Levels(rate,.00046);for(let i=a;i<b;i+=256)l.push(c.map(x=>x.subarray(i,Math.min(b,i+256))),v=>out.push(v));return out};
 const d=new D.Contact(D.background(run(0,5*rate),run(5*rate,25*rate))),js=run(25*rate,n).map(l=>{const r=d.push(l);return[r.state,r.over]});
 const f=path.join(os.tmpdir(),'touch-'+process.pid+'.bin');fs.writeFileSync(f,Buffer.concat(c.map(x=>Buffer.from(x.buffer))));
 const cs=execFileSync('dotnet',[process.argv[2],f,rate]).toString().trim().split(/\r?\n/).map(l=>l.split(' '));fs.unlinkSync(f);
 assert.equal(cs.length,js.length);js.forEach(([s,o],i)=>{assert.equal(cs[i][0],s,'frame '+i);assert(Math.abs(cs[i][1]-o)<.002,'level in frame '+i)});
 const seen=new Set(js.map(x=>x[0]));assert.deepEqual([...seen].sort(),['clean','knock','repeat','still','touch']);console.log(rate,'same in',js.length,'frames');
}
