import {commandText} from './protocol.js';
import {validateNodeTree} from './page-tree.js';

const same=(a,b)=>String(a??'').toLowerCase()===String(b??'').toLowerCase();
export const expectedOwner=domain=>`History${domain[0].toUpperCase()}${domain.slice(1).toLowerCase()}`;
export function moduleDomain(value) {
  const domain=String(value??'').trim().replace(/^history/i,'').toLowerCase();
  if(!/^[a-z][a-z0-9_]*$/.test(domain))throw new Error('owner 必须是模块名或指令域');
  return domain;
}
export function contractDomains(names,suffix) {
  return [...new Set(names.filter(name=>typeof name==='string'&&name.toLowerCase().endsWith(suffix))
    .map(name=>name.slice(0,-suffix.length).toLowerCase()).filter(domain=>domain&&domain!=='aurora'))].sort();
}
export async function readActionDescription(description,owner) {
  const set=await readDescription('action',description,owner);
  // Dispatch syntax is browser-owned; schema, IDs and field types belong to the native reader.
  for(const action of set.actions)commandText(action.command,action.args??{});
  return set.actions.map(action=>({...action,owner}));
}
// Discovery is independent of page descriptions: a module can provide actions without any page.
export async function loadModuleActions(names,invoke,{domain,existing=new Map(),read=readActionDescription}={}) {
  const domains=domain?[domain]:contractDomains(names,'.ui.actions'),actions=new Map(existing),errors=[];
  for(const source of domains) {
    const owner=expectedOwner(source);
    for(const [id,action]of actions)if(same(action.owner,owner))actions.delete(id);
    if(!names.some(name=>same(name,`${source}.ui.actions`)))continue;
    try {
      const declarations=await read(await invoke(`${source}.ui.actions`),owner);
      for(const action of declarations) {
        if(actions.has(action.id)){errors.push(`动作 id 冲突：${action.id}（保留 ${actions.get(action.id).owner}）`);continue;}
        actions.set(action.id,action);
      }
    }catch(error){errors.push(`${source}.ui.actions：${error.message}`);}
  }
  return {actions,errors,asked:domains.length};
}
async function readDescription(kind,description,owner) {
  const response=await fetch(`/api/${kind}-description`,{method:'POST',headers:{'Content-Type':'application/json','X-Aurora-Web':'1'},body:JSON.stringify({owner,description})});
  const result=await response.json();
  if(!response.ok||result.success!==true)throw new Error(result.message||'无法解析模块声明');
  return result.description;
}
export async function readPageDescription(description,owner) {
  return normalizePages(await readDescription('page',description,owner));
}
function normalizePages(set) {
  for(const page of set.pages){
    validateNodeTree(page.content,`${page.id}.content`);
    const side=page.placement.side?.toLowerCase();
    page.placement.side=['left','right','top','bottom','center','tab'].includes(side)?side:'right';
  }
  return set;
}
export async function loadModulePages(domain,invoke,read=readPageDescription) {
  const owner=expectedOwner(domain),set=await read(await invoke(`${domain}.ui.describe`),owner);
  return set.pages.map(page=>({...page,owner,...(page.scene?{scene:owner}:{})}));
}
// Native validation is already done by the node that produced the snapshot.
export async function loadWebRegistration(invoke,refresh=false) {
  let value;
  try { value=await invoke('aurora.ui.registration',refresh?{refresh:'true'}:{}); }
  catch(error) {
    if(/未知指令|command not found|unknown command/i.test(error.message))return null;
    throw error;
  }
  if(!value||!Object.hasOwn(value,'catalog'))return null;
  if(value.schemaVersion!==1||!Array.isArray(value.catalog)||!Array.isArray(value.modules)
    ||!Array.isArray(value.native?.pages)||!Array.isArray(value.native?.actions))
    throw new Error('无法读取页面登记快照');
  const actions=new Map(),errors=[];
  let pages=[],asked=0;
  for(const group of value.modules) {
    const owner=expectedOwner(group.domain);
    errors.push(...group.errors);
    if(group.actions) {
      asked++;
      try {
        for(const action of group.actions)commandText(action.command,action.args??{});
        for(const action of group.actions) {
          if(actions.has(action.id)){errors.push(`动作 id 冲突：${action.id}（保留 ${actions.get(action.id).owner}）`);continue;}
          actions.set(action.id,{...action,owner});
        }
      }catch(error){errors.push(`${group.domain}.ui.actions：${error.message}`);}
    }
    if(group.pages) {
      try {
        const normalized=normalizePages({pages:group.pages});
        pages=replaceOwnerPages(pages,normalized.pages.map(page=>({...page,owner,...(page.scene?{scene:owner}:{})})),owner);
      }catch(error){errors.push(`${group.domain}.ui.describe：${error.message}`);}
    }
  }
  return {catalog:value.catalog,pages,native:normalizePages({...value.native,owner:'HistoryAurora'}),registry:{actions,errors,asked}};
}

export function actionRefreshers(contexts,origin,declaration,descriptor,args) {
  if(!descriptor)return [...contexts].flatMap(context=>context.refreshers);
  const force=same(args.refresh,'true');
  if(descriptor.readonly===true&&!force)return [];
  const owners=new Set([origin.owner,declaration.owner,descriptor.sourceDetail,
    descriptor.domain?expectedOwner(descriptor.domain):null].filter(Boolean).map(value=>value.toLowerCase()));
  const relevant=[...contexts].filter(context=>owners.has(context.owner?.toLowerCase()));
  if(force) {
    const matching=relevant.flatMap(context=>context.dataBindings??[]).filter(binding=>
      same(binding.source?.command,declaration.command)&&(!args.view||same(binding.source.args?.view,args.view)));
    if(matching.length)return matching.map(binding=>()=>binding.refresh());
  }
  return relevant.flatMap(context=>context.refreshers);
}

export function replaceOwnerPages(current,incoming,owner) {
  const retained=current.filter(page=>!same(page.owner,owner));
  for(const page of incoming)if(retained.some(old=>same(old.id,page.id)))throw new Error(`页面 id 冲突：${page.id}`);
  const index=current.findIndex(page=>same(page.owner,owner));
  retained.splice(index<0?retained.length:index,0,...incoming);return retained;
}
