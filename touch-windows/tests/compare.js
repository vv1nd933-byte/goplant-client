// The spectra must be the same in the Windows program and in touch-android: node touch-windows/tests/compare.js <path to Check.dll>
const fs=require('fs'),path=require('path'),os=require('os'),assert=require('assert'),{execFileSync}=require('child_process');
const page=fs.readFileSync(path.join(__dirname,'../../touch-android/assets/index.html'),'utf8');
const D=new Function(page.match(/\/\/ <analyzer>([\s\S]*?)\/\/ <\/analyzer>/)[1]+';return{Analyzer,reference,compare}')();
let seed=1;const rnd=()=>{seed=(seed*1103515245+12345)%2147483648;return seed/1073741824-1},G=.00046;
for(const rate of[24000,48000]){
 // noise, 7.5 and 37.5 Hz, knocks; louder after 6 s
 const n=rate*10,c=[0,1,2].map(()=>new Int16Array(n));for(let i=0;i<n;i++){const t=i/rate,k=t>6?2:1,q=t%3.1,hit=q<.1?6000*Math.exp(-q/.02)*rnd():0;for(let a=0;a<3;a++)c[a][i]=Math.round(800+rnd()*400*k*(1+.3*Math.sin(47*t))+hit+(a+1)*20*k*(Math.sin(2*Math.PI*7.5*t)+3*Math.sin(2*Math.PI*37.5*t)))}
 const file=path.join(os.tmpdir(),'compare-'+process.pid);fs.writeFileSync(file,Buffer.concat(c.map(x=>Buffer.from(x.buffer))));
 const his=execFileSync('dotnet',[process.argv[2],file,String(rate)],{maxBuffer:1<<28}).toString().trim().split(/\r?\n/).map(l=>l.split(' ').map(Number));fs.unlinkSync(file);
 const mine=[],an=new D.Analyzer(rate,G);let ref=null;
 for(let i=0;i<n;i+=256)an.push(c.map(x=>x.subarray(i,i+256)),s=>{ref=ref||D.reference(s);mine.push([s.rms,...s.axes,s.envelopePeak,...D.compare(ref,s).flat(),...s.velocity,...s.envelopeLines])});
 assert.equal(mine.length,his.length);let worst=0;mine.forEach((m,i)=>{assert.equal(m.length,his[i].length);m.forEach((v,j)=>{worst=Math.max(worst,Math.abs(v-his[i][j])/Math.max(1e-6,Math.abs(v)))})});
 assert(worst<1e-6,rate+': differs by '+worst);console.log(rate,'same in',mine.length,'results, the largest difference is',worst.toExponential(1));
}
