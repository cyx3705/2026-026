import {CommandTransportError} from './bridge.js';

const isAurora=name=>name?.toLowerCase()==='historyaurora';
const webIdentity=document.querySelector('.rail-identity span')?.outerHTML;
let switching=false;

// REQ-WEB-057: the stable entry selects the backend using the module's ownership.
export async function moveModule({invoke,command,module,target,onWaiting}) {
  const args={module,target:target.self?'local':target.id};
  if(!isAurora(module)||target.self||target.id==='none'){
    await invoke(command,args);
    return false;
  }
  if(switching)throw new Error('Aurora 正在切换，请等待服务就绪。');
  switching=true;
  try {
    onWaiting(`正在切换到 ${target.label}，等待 Aurora 服务就绪…`);
    let rejection;
    // The source can close this connection before returning a receipt. Keep observing the move.
    void invoke(command,args).catch(error=>{if(!(error instanceof CommandTransportError))rejection=error;});
    const deadline=performance.now()+90000;
    while(performance.now()<deadline){
      await new Promise(resolve=>setTimeout(resolve,800));
      if(rejection)throw rejection;
      const signal=AbortSignal.timeout(2500);
      const directory=await invoke('vulcan.node.devices',{},{signal}).catch(()=>null);
      if(rejection)throw rejection;
      if(!directory?.devices?.some(device=>device.self&&device.id===target.id)
        ||!directory.placements?.some(item=>isAurora(item.module)&&item.ownerNodeId===target.id&&!item.conflict))continue;
      // The target can briefly serve its previous package while the incoming package is attached.
      const html=await fetch(new URL('./index.html',import.meta.url),{cache:'no-store',signal})
        .then(response=>response.ok?response.text():'').catch(()=>'');
      if(!html||!webIdentity||!html.includes(webIdentity))continue;
      location.reload();
      return true;
    }
    throw new Error(`尚未确认 ${target.label} 的 Aurora 已就绪。请先核对模块的装载节点。`);
  } finally {switching=false;}
}
