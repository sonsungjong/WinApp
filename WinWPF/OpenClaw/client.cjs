'use strict';
// Windows node only. Arguments are tokens or a single encoded data object, never shell text.
const {spawnSync}=require('node:child_process');
const path=require('node:path');
const binary=flavor=>path.resolve(__dirname,'../bin/x64/'+flavor+'/WinWPF.exe');
function call(q,fixture){
  const payload=Buffer.from(JSON.stringify(q),'utf8').toString('base64');
  const args=['--request',payload];
  if(fixture){
    if(!/^[0-9a-f]{32}$/.test(fixture))throw Error('invalid fixture');
    args.push(fixture);
  }
  const exe=binary(fixture && process.argv[2]==='fixture' && process.argv[4]==='Debug'?'Debug':'Release');
  const r=spawnSync(exe,args,{windowsHide:true,shell:false,encoding:'utf8',timeout:20000,maxBuffer:12*1024*1024});
  if(r.error)throw r.error;
  if(!r.stdout?.trim())throw Error('WinWPF did not return a response: '+r.status);
  return JSON.parse(r.stdout);
}
function follow(n,fixture){
  if(!Number.isInteger(n)||n<1||n>12)throw Error('follow 1..12');
  let seq=0,latest='',changes=[];
  for(let i=0;i<n;i++){
    const r=call({op:'watch',after:seq},fixture);
    if(!r.ok)return r;
    const text=r.data.lines.map(l=>l.text).join('\n');
    if(i===0||latest!==text)changes.push({seq:r.data.seq,at:r.data.at,text:text.slice(0,380)});
    if(r.data.seq<=seq)break;
    seq=r.data.seq;latest=text;
  }
  return {ok:true,data:{lastSeq:seq,changes}};
}
function main([op,arg]){
  if(op==='follow')return follow(Number(arg??4));
  if(op==='fixture'){
    const r=follow(2,arg);
    if(!r.ok||!r.data.changes[0]?.text.includes('4070'))throw Error('fixture feed');
    return call({op:'say',text:'연속 화면 확인 완료'},arg);
  }
  if(op==='json64'){
    if(!arg||!/^[a-zA-Z0-9+/=]+$/.test(arg)||arg.length>12500)throw Error('Invalid request');
    return call(JSON.parse(Buffer.from(arg,'base64').toString('utf8')));
  }
  if(op==='sample')return call({op:'draw',text:'표시한 영역을 확인하세요.',shapes:[
    {kind:'arrow',x1:.17,y1:.8,x2:.48,y2:.45,stroke:7,color:'#C5B3FF'},
    {kind:'box',x1:.5,y1:.17,x2:.88,y2:.53,stroke:6,color:'#64E4C2'}]});
  if(op==='watch')return call({op:'watch',after:Number(arg||0)});
  if(['turn','status','read','buttons','focus','maximize','restore','up','down','clear','snapshot','preview'].includes(op))return call({op});
  throw Error('Expected status, read, watch, follow, buttons, snapshot, preview, sample, clear, focus, maximize, restore, up, down or json64.');
}
if(require.main===module){
  try{const r=main(process.argv.slice(2));console.log(JSON.stringify(r));if(!r.ok)process.exitCode=1;}
  catch(e){console.log(JSON.stringify({ok:false,error:e.message}));process.exitCode=1;}
}
module.exports={call,follow};
