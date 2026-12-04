// REQ-WEB-040: host-originated UI commands arrive over SSE and are answered by this page.
const headers={'Content-Type':'application/json','X-Aurora-Web':'1'};

let activeLink;
export const browserSessionToken=()=>activeLink?.session??'';

export function clientId() {
  // A duplicated tab can inherit sessionStorage. Keep the ID on this document's connection.
  return [...crypto.getRandomValues(new Uint8Array(16))].map(byte=>byte.toString(16).padStart(2,'0')).join('');
}

export async function recoverBrowserSession(rejected,signal) {
  signal?.throwIfAborted();
  const pending=activeLink?.reconnect(rejected);
  if(!pending)return '';
  if(!signal)return pending;
  let onAbort;
  const canceled=new Promise((_,reject)=>{
    onAbort=()=>reject(signal.reason);
    signal.addEventListener('abort',onAbort,{once:true});
    if(signal.aborted)onAbort();
  });
  try {return await Promise.race([pending,canceled]);}
  finally {signal.removeEventListener('abort',onAbort);}
}

// Shape whatever the local command produced into the host CommandResult form.
export function pushedResult(command,value) {
  if(value===false||value===undefined||value===null)return {success:false,message:`网页不处理 ${command}`};
  if(value===true)return {success:true,message:'操作完成'};
  if(typeof value!=='object')return {success:true,message:String(value)};
  const {browser,...rest}=value;
  return {success:rest.success!==false,message:rest.message??(rest.success===false?'执行失败':'操作完成'),...(rest.data===undefined?{}:{data:rest.data})};
}

export function connectFrontendLink({run,report=()=>{},win=globalThis,doc=globalThis.document,kind}) {
  const id=clientId();
  // REQ-WEB-045: the desktop page reports its shell path over the same push connection.
  const launch=typeof win.oneHistoryShell?.launch==='string'?win.oneHistoryShell.launch:'';
  const mode=kind??(launch?'shell':win.matchMedia?.('(max-width: 767px)').matches?'mobile':'desktop');
  const address=`/api/events?client=${id}&kind=${mode}${launch?`&launch=${encodeURIComponent(launch)}`:''}`;
  const post=(path,body)=>win.fetch(path,{method:'POST',headers,body:JSON.stringify(body)}).catch(()=>undefined);
  const active=()=>post('/api/events/active',{client:id,visible:doc.visibilityState!=='hidden'});
  let source,session='',recovery;

  function finishRecovery(token) {
    if(!recovery)return;
    clearTimeout(recovery.timer);
    recovery.resolve(token);
    recovery=null;
  }

  function open() {
    const stream=new win.EventSource(address);
    source=stream;
    stream.addEventListener('open',()=>{if(source===stream)void active();});
    stream.addEventListener('error',()=>{if(source===stream)session='';});
    stream.addEventListener('session',event=>{
      if(source!==stream)return;
      let token;
      try {token=JSON.parse(event.data).token;}catch{return;}
      if(typeof token==='string'&&/^[0-9A-F]{64}$/.test(token)){
        session=token;
        finishRecovery(token);
      }
    });
    stream.addEventListener('invoke',async event=>{
      if(source!==stream)return;
      let request;
      try {request=JSON.parse(event.data);}catch{return;}
      const replySession=session;
      let result;
      try {result=pushedResult(request.command,await run(request.command,request.args??{},{broadcast:!request.id}));}
      catch(error){result={success:false,message:error?.message??String(error)};}
      if(request.id)await post('/api/events/reply',{id:request.id,session:replySession,result});
      else if(result.success===false)report(new Error(result.message));
    });
  }

  function reconnect(rejected) {
    if(session&&session!==rejected)return Promise.resolve(session);
    if(recovery)return recovery.promise;
    let resolve;
    const promise=new Promise(done=>{resolve=done;});
    recovery={promise,resolve,timer:setTimeout(()=>finishRecovery(''),8000)};
    session='';
    source.close();
    open();
    return promise;
  }

  const link={id,get session(){return session;},reconnect,close(){
    const previous=source;
    source=null;
    previous?.close();
    session='';
    finishRecovery('');
    if(activeLink===link)activeLink=null;
    win.removeEventListener?.('focus',active);
    doc.removeEventListener?.('visibilitychange',active);
  }};
  activeLink=link;
  open();
  win.addEventListener('focus',active);
  doc.addEventListener('visibilitychange',active);
  return link;
}
