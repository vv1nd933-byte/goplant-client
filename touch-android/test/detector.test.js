// The contact detector on made-up sounds: node touch-android/test/detector.test.js
// Friction is band noise that rises and falls smoothly, a knock is a decaying tone, both on top of the noise of turning.
const fs=require('fs'),path=require('path'),assert=require('assert');
const page=fs.readFileSync(path.join(__dirname,'../assets/index.html'),'utf8');
const D=new Function(page.match(/\/\/ <detector>([\s\S]*?)\/\/ <\/detector>/)[1]+';return{Levels,background,Contact,FRAME}')();
let seed=1;const rnd=()=>{seed=(seed*1103515245+12345)%2147483648;return seed/1073741824-1};
const G=.00046;
// parts(t) gives extra samples in counts; turn is the amplitude of the noise of turning
function signal(sec,rate,turn,extra=()=>0){const n=Math.round(sec*rate),c=[0,1,2].map(()=>new Int16Array(n));let low=0;
 for(let i=0;i<n;i++){const t=i/rate;low+=.02*(rnd()-low);const e=extra(t);for(let k=0;k<3;k++)c[k][i]=1200+rnd()*6+turn*(rnd()*(1+.3*Math.sin(2.5*t))+4*low)+e*[.4,.6,1][k]}return c}
const levels=(c,rate)=>{const out=[],l=new D.Levels(rate,G);for(let i=0;i<c[0].length;i+=256)l.push(c.map(x=>x.subarray(i,i+256)),v=>out.push(v));return out};
const run=(bg,c,rate)=>{const d=new D.Contact(bg),s=levels(c,rate).map(l=>d.push(l));return{d,s,states:new Set(s.map(x=>x.state))}};
const knock=(at,a,f=1800,tau=.03)=>t=>t>=at&&t<at+1?a*Math.exp(-(t-at)/tau)*Math.sin(2*Math.PI*f*(t-at)):0;
const rub=(at,len,a)=>t=>t>at&&t<at+len?a*rnd()*Math.sin(Math.PI*(t-at)/len):0;
for(const rate of[24000,48000]){
 const bg=D.background(levels(signal(5,rate,0),rate),levels(signal(20,rate,15),rate));
 assert(bg.hearsTurning&&!bg.uneven);
 let r=run(bg,signal(60,rate,15),rate);assert.deepEqual([...r.states],['clean'],'false alarm on plain turning');
 r=run(bg,signal(6,rate,0),rate);assert.equal(r.s.at(-1).state,'still');
 r=run(bg,signal(10,rate,15,rub(4,1.2,60)),rate);assert.equal(r.d.touches,1);
 const at=r.s.find(x=>x.state==='touch').t;assert(at>4&&at<4.9,'contact found at '+at);
 assert.equal(run(bg,signal(10,rate,15,rub(4,.6,120)),rate).d.touches,1,'a contact over a part of the turn');
 for(const a of[300,3000,30000]){r=run(bg,signal(8,rate,15,knock(4,a)),rate);assert(!r.d.touches,'knock '+a+' taken for a contact');assert(r.states.has('knock'))}
 r=run(bg,signal(20,rate,15,t=>[4,9,14].reduce((s,a)=>s+rub(a,.15,150)(t),0)),rate);assert(r.states.has('repeat')&&!r.d.touches,'short contact once a turn');
 r=run(bg,signal(10,rate,15,t=>knock(4,20000)(t)+rub(4.2,2,80)(t)),rate);assert.equal(r.d.touches,1,'a knock hides the contact');
}
module.exports={D,levels,run,signal};
console.log('OK');
