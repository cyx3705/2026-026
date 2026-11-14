import {test} from 'node:test';
import assert from 'node:assert/strict';
import {chartData} from '../../b-Code-Web/wwwroot/bar-chart.js';
const cols=[{key:'date'},{key:'views'},{key:'ips'}];
test('chart handles zero, numeric strings, empty and invalid data',()=>{
 assert.equal(chartData([{date:'today',views:'23',ips:'10'}],cols).max,23);
 assert.equal(chartData([{date:'today',views:'0',ips:'0'}],cols).max,1);
 assert.deepEqual(chartData([],cols).items,[]);
 for(const value of ['NaN','',null,-1,Infinity])assert.throws(()=>chartData([{views:value,ips:0}],cols));
});
