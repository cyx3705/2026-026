import {test} from 'node:test';
import assert from 'node:assert/strict';
import {createRequire} from 'node:module';
const {chromium}=createRequire(import.meta.url)('playwright');
test('bar chart and table share usable space and render refreshed rows',async()=>{
 const b=await chromium.launch({channel:'msedge',headless:true});
 try{
  const p=await b.newPage({viewport:{width:1440,height:900}});let value='23';
  const columns=[{key:'date',title:'日期'},{key:'views',title:'访问量'}];
  await p.route('**/api/command',async route=>{
   const text=route.request().postDataJSON().text;let data={};
   if(text==='vulcan.command.list')data=[{commandName:'demo.ui.describe'},{commandName:'demo.ui.actions'}];
   if(text==='demo.ui.actions')data={schemaVersion:1,owner:'HistoryDemo',actions:[]};
   if(text==='demo.ui.describe')data={schemaVersion:1,owner:'HistoryDemo',pages:[{id:'chart',title:'图表',scene:'HistoryDemo',placement:{side:'center'},content:{type:'stack',children:[{type:'barChart',id:'trend',columns,dataSource:{command:'demo.rows'}},{type:'table',columns,dataSource:{command:'demo.rows'}}]}}]};
   if(text==='demo.rows')data=[{date:'11-14',views:value},{date:'11-13',views:'0'}];
   await route.fulfill({json:{success:true,data}});
  });
  await p.goto(process.env.AURORA_WEB_URL||'http://127.0.0.1:5280');
  await p.waitForSelector('.bar-chart-bar');
  assert.equal(await p.locator('.bar-chart-bar').count(),2);
  assert.ok((await p.locator('.bar-chart').boundingBox()).height>100);
  assert.ok((await p.locator('.bar-chart-bar').first().boundingBox()).height>20);
  assert.match(await p.locator('.aurora-table').innerText(),/23/);
  value='59';await p.reload();await p.waitForSelector('.bar-chart-bar');
  assert.match(await p.locator('.bar-chart').innerText(),/59/);
 }finally{await b.close();}
});
