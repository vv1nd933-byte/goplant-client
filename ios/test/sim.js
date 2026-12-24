// Runs inside the page in the iOS simulator (see .github/workflows/ios.yml): connect, record one point, share.
const $ = id => document.getElementById(id);
const until = async (what, f, ms = 60000) => { const t = Date.now(); while (!f()) { if (Date.now() - t > ms) throw new Error(what + ': ' + $('bcMsg').textContent + ' / ' + $('bpMsg').textContent); await new Promise(r => setTimeout(r, 100)); } };
$('nBt').click(); $('bcConn').click();
await until('connect', () => /123456/.test($('bcInfo').textContent));
$('bPic').querySelector('[data-p="3"]').click(); $('bpGo').click();
await until('record', () => /Точка 3 готова/.test($('bpMsg').textContent));
$('bpView').scrollIntoView();
navigator.share = (share => async d => { window.shared = d.files[0].size; return share(d); })(navigator.share);
$('baShare').click();
await until('share', () => window.shared);
await new Promise(r => setTimeout(r, 4000));
return 'PASS origin=' + location.origin + ' ' + $('baText').textContent + ' zip=' + window.shared;
