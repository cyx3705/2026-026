import test from 'node:test';
import assert from 'node:assert/strict';
import {clientId,pushedResult,connectFrontendLink,browserSessionToken} from '../../b-Code-Web/wwwroot/frontend-link.js';
import {requestCommand} from '../../b-Code-Web/wwwroot/bridge.js';

test('REQ-WEB-040: pushed results take the host CommandResult shape', () => {
  assert.deepEqual(pushedResult('aurora.ui.show',true),{success:true,message:'操作完成'});
  assert.deepEqual(pushedResult('aurora.x.y',false),{success:false,message:'网页不处理 aurora.x.y'});
  assert.deepEqual(pushedResult('aurora.ui.dialog',{success:true,message:'已确认',data:'a',browser:true}),{success:true,message:'已确认',data:'a'});
  assert.deepEqual(pushedResult('aurora.ui.dialog',{success:false,message:'已取消'}),{success:false,message:'已取消'});
});

test('REQ-WEB-040: each loaded page has independent connection identity', () => {
  const first=clientId(), second=clientId();
  assert.match(first,/^[0-9a-f]{32}$/);
  assert.match(second,/^[0-9a-f]{32}$/);
  assert.notEqual(first,second);
});

test('REQ-WEB-040: an invoke event runs locally and posts exactly one reply', async () => {
  const posts=[],listeners={},docListeners={};
  class FakeSource {constructor(url){this.url=url;FakeSource.last=this;} addEventListener(name,handler){listeners[name]=handler;} close(){}}
  const win={EventSource:FakeSource,sessionStorage:null,matchMedia:()=>({matches:false}),addEventListener(){},
    fetch:async(path,init)=>{posts.push([path,JSON.parse(init.body)]);return {ok:true};}};
  const doc={visibilityState:'visible',addEventListener:(name,handler)=>{docListeners[name]=handler;}};
  const link=connectFrontendLink({win,doc,run:async(command,args)=>{if(command==='boom')throw new Error('炸了');return {success:true,message:`${command}:${args.kind}`};}});
  assert.equal(FakeSource.last.url,`/api/events?client=${link.id}&kind=desktop`);
  const token='A'.repeat(64);
  listeners.session({data:JSON.stringify({token})});
  await listeners.invoke({data:JSON.stringify({id:'r1',command:'aurora.ui.dialog',args:{kind:'confirm'}})});
  assert.deepEqual(posts.at(-1),['/api/events/reply',{id:'r1',session:token,result:{success:true,message:'aurora.ui.dialog:confirm'}}]);
  await listeners.invoke({data:JSON.stringify({id:'r2',command:'boom',args:{}})});
  assert.equal(posts.at(-1)[1].result.success,false);
  const before=posts.length;
  await listeners.invoke({data:JSON.stringify({id:'',command:'aurora.ui.reloadpages',args:{}})});
  assert.equal(posts.length,before,'broadcasts need no reply');
});

test('REQ-WEB-045: inside the app shell the page reports the shell path', () => {
  class FakeSource {constructor(url){this.url=url;FakeSource.last=this;} addEventListener(){} close(){}}
  const win={EventSource:FakeSource,sessionStorage:null,matchMedia:()=>({matches:true}),addEventListener(){},fetch:async()=>({ok:true}),
    oneHistoryShell:{version:1,launch:'C:/Tools/Aurora Shell/AuroraShell.exe'}};
  const link=connectFrontendLink({win,doc:{visibilityState:'visible',addEventListener(){}},run:async()=>true});
  assert.equal(FakeSource.last.url,`/api/events?client=${link.id}&kind=shell&launch=${encodeURIComponent('C:/Tools/Aurora Shell/AuroraShell.exe')}`);
});


test('REQ-WEB-040: an expired session renews once for concurrent commands', async t=>{
  const streams=[],calls=[];
  class FakeSource {
    constructor(url){this.url=url;this.listeners={};streams.push(this);}
    addEventListener(name,handler){this.listeners[name]=handler;}
    session(token){this.listeners.session({data:JSON.stringify({token})});}
    close(){this.closed=true;}
  }
  const win={EventSource:FakeSource,matchMedia:()=>({matches:false}),addEventListener(){},fetch:async()=>({ok:true})};
  const doc={visibilityState:'visible',addEventListener(){}};
  const link=connectFrontendLink({win,doc,run:async()=>true});
  t.after(()=>link.close());
  const old='A'.repeat(64),fresh='B'.repeat(64);
  streams[0].session(old);
  const originalFetch=globalThis.fetch;
  t.after(()=>{globalThis.fetch=originalFetch;});
  globalThis.fetch=async(path,init)=>{
    const text=JSON.parse(init.body).text, session=init.headers['X-Aurora-Session'];
    calls.push({text,session});
    if(session===old)return new Response('',{status:403,headers:{'X-Aurora-Session-Expired':'1'}});
    assert.equal(session,fresh);
    return Response.json({success:true,data:text});
  };
  const commands=Promise.all([requestCommand('demo.item.update'),requestCommand('demo.item.list')]);
  await new Promise(resolve=>setImmediate(resolve));
  assert.equal(streams.length,2);
  assert.equal(streams[0].closed,true);
  assert.equal(streams[0].url,streams[1].url);
  streams[0].session('C'.repeat(64));
  assert.equal(browserSessionToken(),'');
  streams[1].session(fresh);
  assert.deepEqual((await commands).map(item=>item.data),['demo.item.update','demo.item.list']);
  assert.deepEqual(calls,[
    {text:'demo.item.update',session:old},{text:'demo.item.list',session:old},
    {text:'demo.item.update',session:fresh},{text:'demo.item.list',session:fresh},
  ]);
});

test('REQ-WEB-040: a plain 403 does not resend a command',async t=>{
  class FakeSource {
    constructor(){FakeSource.current=this;}
    addEventListener(name,handler){if(name==='session')this.session=handler;}
    close(){}
  }
  const win={EventSource:FakeSource,matchMedia:()=>({matches:false}),addEventListener(){},fetch:async()=>({ok:true})};
  const doc={visibilityState:'visible',addEventListener(){}};
  const link=connectFrontendLink({win,doc,run:async()=>true});
  t.after(()=>link.close());
  const original=FakeSource.current;
  original.session({data:JSON.stringify({token:'A'.repeat(64)})});
  let sent=0;
  const originalFetch=globalThis.fetch;
  t.after(()=>{globalThis.fetch=originalFetch;});
  globalThis.fetch=async()=>{sent++;return Response.json({success:false,message:'来源不允许'},{status:403});};
  await assert.rejects(requestCommand('demo.item.update'),/来源不允许/);
  assert.equal(sent,1);
  assert.equal(FakeSource.current,original);
});
