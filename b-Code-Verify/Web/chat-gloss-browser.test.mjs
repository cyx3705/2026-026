import {test} from 'node:test';
import assert from 'node:assert/strict';
import {createRequire} from 'node:module';
const {chromium}=createRequire(import.meta.url)('playwright');
const base=process.env.AURORA_WEB_URL||'http://127.0.0.1:5280';

test('REQ-WEB-018: chatTimeline renders each supplied gloss below its English word',async()=>{
  const browser=await chromium.launch({channel:process.env.AURORA_BROWSER_CHANNEL||'msedge',headless:true});
  try {
    const page=await browser.newPage({viewport:{width:1200,height:800}});page.setDefaultTimeout(5000);
    await page.route('**/api/command',async route=>{
      const text=route.request().postDataJSON().text;let data=[];
      if(text==='vulcan.command.list')data=[{commandName:'demo.ui.describe'},{commandName:'demo.ui.actions'}];
      else if(text==='demo.ui.describe')data={schemaVersion:1,owner:'HistoryDemo',pages:[
        {id:'contacts',title:'会话页',placement:{side:'left',ratio:.3},content:{type:'conversationList',id:'contacts',channel:'demo.chat',dataSource:{command:'demo.data',args:{view:'conversations'}}}},
        {id:'chat',title:'消息页',placement:{side:'center'},content:{type:'chatTimeline',id:'messages',source:'{selection.demo.chat.title}',dataSource:{command:'demo.data',args:{view:'messages',id:'{selection.demo.chat.id}'}}}}
      ]};
      else if(text==='demo.ui.actions')data={schemaVersion:1,owner:'HistoryDemo',actions:[]};
      else if(text.includes('view="conversations"'))data=[{id:'a',title:'会话甲',last:'最新消息'}];
      else if(text.includes('view="messages"'))data=[{id:'m1',who:'Echo',time:'',text:'I went to the bank.',direction:'in',words:[
        {start:2,end:6,word:'went',gloss:'去'},
        {start:14,end:18,word:'bank',gloss:'银行'}
      ]}];
      await route.fulfill({json:{success:true,data,message:'操作完成'}});
    });
    await page.goto(base);
    await page.getByRole('button',{name:/会话甲/}).click();
    await page.locator('.chat-word-zh').first().waitFor();
    assert.deepEqual(await page.locator('.chat-word-en').allTextContents(),['went','bank']);
    assert.deepEqual(await page.locator('.chat-word-zh').allTextContents(),['去','银行']);
    const english=await page.locator('.chat-word-en').first().boundingBox();
    const chinese=await page.locator('.chat-word-zh').first().boundingBox();
    assert.ok(english&&chinese&&chinese.y>english.y,'中文释义必须位于对应英文单词下方');
    assert.equal(await page.locator('.chat-text').first().textContent(),'I went去 to the bank银行.');
  } finally {await browser.close();}
});
