import {browserSessionToken,recoverBrowserSession} from './frontend-link.js';
import {commandText,payload} from './protocol.js';

export class CommandTransportError extends Error {}

async function postCommand(text,session,signal) {
  const headers={'Content-Type':'application/json','X-Aurora-Web':'1'};
  if(session)headers['X-Aurora-Session']=session;
  try {return await fetch('/api/command',{method:'POST',headers,body:JSON.stringify({text}),signal});}
  catch(error){if(signal?.aborted||error.name==='AbortError')throw error;throw new CommandTransportError('无法连接 Aurora Web 服务');}
}

export async function requestCommand(text,{signal}={}) {
  const session=browserSessionToken();
  if(!session&&/^diana\.view\.capture(?:\s|$)/i.test(text.trimStart()))
    throw new Error('页面尚未连接截图服务，请稍后重试。');
  let response=await postCommand(text,session,signal);
  // Only the Aurora session check sets this header, before calling the host.
  if(session&&response.status===403&&response.headers.get('X-Aurora-Session-Expired')==='1'){
    const renewed=await recoverBrowserSession(session,signal);
    if(!renewed)throw new Error('Aurora 网页会话正在重新连接，请稍后重试。');
    response=await postCommand(text,renewed,signal);
  }
  let result;
  const unavailable=[502,503,504].includes(response.status);
  try {result=await response.json();}
  catch {
    const ErrorType=response.ok||unavailable?CommandTransportError:Error;
    throw new ErrorType(`网关返回无效响应（${response.status}）`);
  }
  if(unavailable)throw new CommandTransportError(result.message||`连接失败 ${response.status}`);
  if(!response.ok||result.success===false)throw new Error(result.message||`连接失败 ${response.status}`);
  return result;
}

// Data reads never dispatch UI commands in this browser or forward its credentials to JavaScript.
export async function invoke(name,args,options) {return payload(await requestCommand(commandText(name,args),options));}
