import {el} from './dom.js';
import {bindSnapshot} from './data-view.js';
import {rowsOf} from './protocol.js';

export function chartData(data,columns) {
  if(!Array.isArray(columns)||columns.length<2||columns.some(c=>!c.key))throw new Error('柱状图需要标签列和数值列');
  const rows=rowsOf(data);
  if(!Array.isArray(rows))throw new Error('图表行集必须是数组');
  const items=rows.map(row=>({label:String(row[columns[0].key]??''),values:columns.slice(1).map(c=>{
    const raw=row[c.key],value=Number(raw);
    if(raw==null||String(raw).trim()===''||!Number.isFinite(value)||value<0)throw new Error(`图表数值无效：${c.key}`);
    return value;
  })}));
  return {items,max:Math.max(1,...items.flatMap(r=>r.values)),series:columns.slice(1)};
}
export function renderBarChart(node,context,hooks) {
  const box=el('section',undefined,'bar-chart'),heading=el('div',node.text??'柱状图','bar-chart-heading');
  const caption=el('p','正在读取数据…','node-caption'),scroll=el('div',undefined,'bar-chart-scroll');
  box.append(heading,caption,scroll);
  const clear=()=>{scroll.replaceChildren();caption.textContent='';};
  bindSnapshot(node,box,context,hooks,{interval:0,
    transform:data=>chartData(data,node.columns),onClear:clear,
    onError:error=>{caption.textContent=error.message;hooks.report?.(error);},
    onData:({items,max,series})=>{
      clear();caption.textContent=items.length?`${series.map(c=>c.title??c.key).join(' / ')} · 纵轴 0–${max}`:'暂无数据';
      if(items.length){
        caption.replaceChildren(...series.map((c,i)=>{const label=el('span',c.title??c.key,'bar-chart-legend');label.dataset.series=String(i%2);return label;}),el('span',` · 纵轴 0–${max}`));
      }
      const plot=el('div',undefined,'bar-chart-plot');
      plot.style.minWidth=`${items.length*64}px`;
      for(const row of items){
        const group=el('div',undefined,'bar-chart-group'),bars=el('div',undefined,'bar-chart-bars');
        row.values.forEach((value,i)=>{
          const bar=el('div',undefined,'bar-chart-bar');bar.dataset.series=String(i%2);
          bar.style.height=`${value/max*100}%`;bar.title=`${row.label} · ${series[i].title??series[i].key}：${value}`;
          bar.setAttribute('role','img');bar.setAttribute('aria-label',bar.title);
          const number=el('span',String(value),'bar-chart-value');bar.append(number);bars.append(bar);
        });
        group.append(bars,el('span',row.label,'bar-chart-label'));plot.append(group);
      }
      scroll.append(plot);
    }
  });
  return box;
}
