import {el,button} from './dom.js';
import {moveModule} from './service-handoff.js';

function field(text,input) {
  const label=el('label',undefined,'device-manager-field');
  input.setAttribute('aria-label',text);
  label.append(el('span',text),input);
  return label;
}

function option(value,text) {
  const item=el('option',text);
  item.value=value;
  return item;
}

function selectedOptions(select,items,placeholder) {
  const previous=select.value;
  select.replaceChildren(option('',placeholder),...items);
  if(items.some(item=>item.value===previous))select.value=previous;
}

export function openDeviceManager({dialog,invoke,refresh}) {
  const body=el('div',undefined,'stack device-manager');
  const list=el('ul',undefined,'stack device-manager-list');
  const controls=el('fieldset',undefined,'stack device-manager-controls');
  const status=el('p','','device-manager-status');
  status.setAttribute('role','status');

  const moduleSelect=el('select'),target=el('select'),kind=el('select');
  kind.append(option('docker','Linux Docker'),option('linux','Linux 服务'),option('windows','Windows'));
  const alias=el('input'),port=el('input'),label=el('input'),container=el('input');
  alias.maxLength=100; alias.autocomplete='off'; alias.spellcheck=false;
  label.maxLength=80;
  container.maxLength=100;container.placeholder='historyvulcan';
  port.type='number';port.min='1';port.max='65535';port.value='47884';
  let devices=[],busy=false,reading=false,signature;

  function feedback(message,failed=false) {
    status.textContent=message;
    status.toggleAttribute('data-error',failed);
  }

  function toggleActions() {
    deploy.disabled=!moduleSelect.value||!target.value;
    pair.disabled=!alias.value.trim();
    pairDeploy.disabled=!alias.value.trim()||!moduleSelect.value;
  }

  async function load() {
    if(reading)return;
    reading=true;
    try {
      const data=await invoke('vulcan.node.devices');
      if(!modal.open)return;
      devices=data.devices??[];
      const modules=[...(data.installed??[])].sort((a,b)=>a.localeCompare(b,'zh-CN'));
      const nextSignature=JSON.stringify([modules,devices]);
      if(nextSignature===signature)return;
      signature=nextSignature;
      selectedOptions(moduleSelect,modules.map(name=>option(name,name)),'选择模块');
      selectedOptions(target,devices.map(item=>option(item.self?'local':item.id,item.label)),'选择目标节点');
      list.replaceChildren(...devices.map(device=>{
        const row=el('li',undefined,'device-manager-device');
        const summary=el('div',undefined,'stack');
        const state=device.self?'本机':device.connected?'在线':device.enabled===false?'已下线':'未连接';
        summary.append(el('strong',device.label),el('span',state,'device-manager-state'));
        if(device.lastError&&device.enabled!==false)summary.append(el('span',device.lastError,'device-manager-state'));
        row.append(summary);
        if(!device.self){
          const actions=el('div',undefined,'panel-row');
          const control=(on,text)=>button(text,()=>run(on?'正在连接…':'正在断开…',async()=>{
            await invoke('vulcan.node.connection',{node:device.id,on:String(on)});
            return on?`${device.label} 已上线`:`${device.label} 已下线`;
          }));
          if(!device.connected)actions.append(control(true,device.enabled===false?'上线':'连接'));
          if(device.enabled!==false)actions.append(control(false,'下线'));
          row.append(actions);
        }
        return row;
      }));
      toggleActions();
    } finally { reading=false; }
  }

  async function run(message,operation) {
    if(busy)return;
    busy=true;controls.disabled=true;feedback(message);
    try {
      const message=await operation();
      if(message===undefined)return;
      feedback(message);
      await load();
    } catch(error) {
      feedback(error.message,true);
      await load().catch(()=>{});
    } finally {
      controls.disabled=false;busy=false;toggleActions();
    }
  }

  async function deployModule(name,node,printName) {
    const device=devices.find(item=>(item.self?'local':item.id)===node)??{id:node,label:printName};
    const moved=await moveModule({invoke,command:'vulcan.node.deploy',module:name,target:device,onWaiting:feedback});
    if(moved)return;
    await refresh().catch(()=>{});
    return `${name} 已部署到 ${printName}`;
  }

  async function pairDevice(alsoDeploy) {
    const host=alias.value.trim(),name=moduleSelect.value,number=Number(port.value);
    if(!port.checkValidity()||!Number.isInteger(number)||number<1||number>65535)throw new Error('端口必须在 1 到 65535 之间');
    const args={alias:host,kind:kind.value,port:String(number)};
    if(label.value.trim())args.label=label.value.trim();
    if(kind.value==='docker'&&container.value.trim())args.container=container.value.trim();
    const response=await invoke('vulcan.node.pairssh',args);
    await load();
    target.value=response.nodeId;
    if(alsoDeploy)return deployModule(name,response.nodeId,label.value.trim()||host);
    return `${label.value.trim()||host} 已连接`;
  }

  const deploy=button('部署',()=>run('正在连接目标并部署…',()=>deployModule(moduleSelect.value,target.value,
    devices.find(item=>(item.self?'local':item.id)===target.value)?.label??target.value)));
  const pair=button('连接设备',()=>run('正在通过 SSH 配对…',()=>pairDevice(false)));
  const pairDeploy=button('连接并部署',()=>run('正在通过 SSH 配对并部署…',()=>pairDevice(true)));
  moduleSelect.addEventListener('change',toggleActions);
  target.addEventListener('change',toggleActions);
  alias.addEventListener('input',toggleActions);

  const deployRow=el('div',undefined,'device-manager-fields');
  deployRow.append(field('模块',moduleSelect),field('目标节点',target),deploy);
  const ssh=el('details');
  ssh.append(el('summary','通过 SSH 添加设备'));
  const sshFields=el('div',undefined,'device-manager-fields');
  const dockerField=field('容器名（选填）',container);
  kind.addEventListener('change',()=>{dockerField.hidden=kind.value!=='docker';});
  sshFields.append(field('SSH 主机或别名',alias),field('宿主类型',kind),field('节点端口',port),field('显示名称（选填）',label),dockerField);
  const sshButtons=el('div',undefined,'panel-row');
  sshButtons.append(pair,pairDeploy);
  ssh.append(sshFields,sshButtons);
  controls.append(list,deployRow,ssh);
  body.append(controls,status);
  const modal=dialog('设备管理',body);
  selectedOptions(moduleSelect,[],'选择模块');
  selectedOptions(target,[],'选择目标节点');
  toggleActions();
  void load().catch(error=>feedback(error.message,true));
  const timer=setInterval(()=>{if(!busy)void load().catch(error=>feedback(error.message,true));},3500);
  modal.addEventListener('close',()=>clearInterval(timer),{once:true});
  return modal;
}
