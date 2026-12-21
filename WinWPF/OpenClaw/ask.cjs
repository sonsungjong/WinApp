'use strict';
// CLI profile handles authentication. No keys on disk, no local agent, no remote execution fallback.
const {pathToFileURL}=require('node:url');
const path=require('node:path'),crypto=require('node:crypto');
const emit=o=>console.log(JSON.stringify(o));
async function run(){
  let text='';
  for await(const part of process.stdin){text+=part;if(text.length>6500000)throw Error('size');}
  const {session,message,image,images=image?[image]:[],model,effort,context,role}=JSON.parse(text);
  if(!/^gpt-[a-z0-9.-]+$/.test(model)||!['low','medium','high','xhigh','max','ultra'].includes(effort))throw Error('unsupported model');
  if(!/^[a-f0-9]{32}$/.test(session)||!message||message.length>600||!Array.isArray(images)||images.some(x=>typeof x!=='string'||!x.startsWith('/9j/')))throw Error('input');
  const runtime=path.join(process.env.APPDATA,'npm','node_modules','openclaw','dist','plugin-sdk','gateway-runtime.js');
  const sdk=await import(pathToFileURL(runtime));
  const opts={json:true,timeout:'120000'};
  if(await sdk.isImplicitLocalGatewayTargetFromCli(opts)){
    emit({ok:false,error:'DGX용 OpenClaw 원격 프로필이 필요합니다. 현재 CLI는 로컬을 가리켜 화면을 전송하지 않았습니다.'});return;
  }
  const route='route-'+crypto.createHash('sha256').update('winwpf|4070PC|pc4070|openai/'+model+'|'+effort+'|'+session).digest('hex').slice(0,32);
  const question=[role,'Previous actions and evidence: '+JSON.stringify(context),'User: '+JSON.stringify(message)].join('\n');
  const request={agentId:'pc4070',sessionId:route,model:'openai/'+model,thinking:effort,
    message:question,attachments:images.map((content,i)=>({type:'image',mimeType:'image/jpeg',fileName:'screen-'+(i+1)+'.jpg',content})),
    deliver:false,timeout:110,idempotencyKey:crypto.randomUUID()};
  const final=await sdk.callGatewayFromCli('agent',opts,request,{expectFinal:true,progress:false});
  const result=final.result??final;
  const meta=result.meta?.agentMeta;
  if(!meta||!['openai','openai-codex'].includes(meta.provider)||meta.model!==model||result.meta?.requestShaping?.thinking!==effort){
    emit({ok:false,error:'응답 모델 또는 추론 강도 확인 실패. 작업을 실행하지 않았습니다.'});return;
  }
  const answer=result.payloads?.filter(x=>!x.isError&&x.text).map(x=>x.text).join('\n');
  if(!answer)throw Error('missing reply');
  emit({ok:true,answer});
}
run().catch(()=>emit({ok:false,error:'DGX Gateway 연결, 이미지 권한 및 응답을 확인하세요. 자동 재시도하지 않습니다.'}));
