import { archivePresentation } from './archive-model.mjs';
const comparer = new Intl.Collator('ru', { sensitivity: 'base', numeric: true });
const filePlural = new Intl.PluralRules('ru');
function changedFiles(summary) {
  if (!summary?.isDirty) return null;
  const count = summary.changedFileCount;
  if (!Number.isSafeInteger(count) || count <= 0) return { label: 'Есть изменения', description: 'Есть незакоммиченные изменения. Число файлов не подтверждено.' };
  const label = `${count.toLocaleString('ru')} ${{one:'файл',few:'файла',many:'файлов',other:'файла'}[filePlural.select(count)]}`;
  return { label, description: `Незакоммиченные изменения: ${label}.` };
}
export function pathKey(value) { const path=String(value??'').replace(/\\/g,'/').replace(/\/+$/,'');return /^[a-z]:\//i.test(path)||path.startsWith('//')?path.toLowerCase():path; }
export function samePath(a,b) { return pathKey(a)===pathKey(b); }
export function worktreeName(path) { const value=String(path??'').replace(/\\/g,'/').replace(/\/+$/,'');return value.slice(value.lastIndexOf('/')+1)||String(path??''); }
export const stateChoices = [{ id:'dirty',label:'С незакоммиченными изменениями' },{ id:'clean',label:'Без незакоммиченных изменений' },{ id:'ahead',label:'Есть незапушенные коммиты' },{ id:'unavailable',label:'Путь недоступен' }];
export const typeChoices = [{id:'all',label:'Все'},{id:'main',label:'Основная копия'},{id:'linked',label:'Дополнительные worktree'},{id:'archived',label:'С архивом'}];
export const sortChoices = [{id:'branch-asc',label:'По названию ветки (А–Я)'},{id:'branch-desc',label:'По названию ветки (Я–А)'},{id:'commit-new',label:'По последнему коммиту — новые'},{id:'commit-old',label:'По последнему коммиту — старые'},{id:'problems',label:'С проблемами в начале'}];
export function selection(value) { return { search:typeof value?.search==='string'?value.search:'',states:stateChoices.filter(s=>value?.states?.includes?.(s.id)).map(s=>s.id),type:typeChoices.some(t=>t.id===value?.type)?value.type:'all',sort:sortChoices.some(t=>t.id===value?.sort)?value.sort:'branch-asc' }; }
export function rows(inventory, selected, pinned=new Set()) {
  const search=selected.search.trim().toLocaleLowerCase('ru');
  return (inventory?.worktrees??[]).map(tree=>{
    const s=tree.summary, available=tree.exists&&!tree.prunable&&s?.accessible!==false, ready=available&&s?.state==='Ready', badges=[];
    const add=(label,tone='neutral',title=label)=>badges.push({label,tone,title});
    if(tree.archive){const view=archivePresentation(tree.archive);add(view.label,view.tone==='archived'?'neutral':'attention',view.message);}
    else if(!available)add(tree.missingConfirmed===true?'Папка отсутствует':'Нет доступа к папке','attention',tree.missingConfirmed===true?'По последней проверке папка отсутствует, но её регистрация осталась в Git.':s?.message??'Отсутствие папки не подтверждено. Проверьте доступ.');
    else if(tree.restorationPending)add('Git-данные обновляются','neutral','Восстановление подтверждено. Новый снимок Git ещё загружается; команды повторно проверяют актуальное состояние перед выполнением.');
    else if(!ready&&!tree.gitPending&&!tree.gitError)add('Git-статус недоступен','attention',s?.message??'Неизвестный статус не считается чистым.');
    else if(ready) { if(s.hasConflicts)add('Конфликты','error');
      if(s.ahead>0)add(`+${s.ahead} впереди`,'normal'); if(s.behind>0)add(`−${s.behind} позади`,'attention');
      if(s.upstreamState==='None')add('Upstream не настроен','neutral','Для этой ветки upstream не настроен. Это не признак того, что ветка слита или удалена.'); if(s.upstreamState==='Missing')add('Upstream недоступен','error','Upstream настроен, но соответствующая ссылка недоступна в локальном Git-снимке.'); if(s.upstreamState==='Detached')add('Detached HEAD'); if(s.upstreamState==='Unborn')add('Без коммитов'); }
    if(tree.locked)add('Заблокирован');
    const time=ready&&s.lastCommitAt?Date.parse(s.lastCommitAt):null;
    return {...tree,pinned:pinned.has(pathKey(tree.path)),available,branchLabel:tree.branch??'Detached HEAD',badges,changedFiles:ready&&!tree.archive&&!tree.restorationPending?changedFiles(s):null,time:Number.isFinite(time)?time:null,dirty:ready?s.isDirty:null,ahead:ready?s.ahead:null,
      rank:!available?0:s?.hasConflicts?1:!ready?2:s.behind>0?3:s.isDirty?4:s.ahead>0?5:s.upstreamState!=='Ready'?6:7};
    }).filter(t=>(!search||[t.path,t.branch,t.head].some(v=>v?.toLocaleLowerCase('ru').includes(search)))&&(selected.type==='all'||(selected.type==='archived'?!!t.archive||!!t.savedArchives?.length:selected.type==='main'?t.isMainWorktree:!t.isMainWorktree&&!t.archive))&&(!selected.states.length||selected.states.some(s=>s==='dirty'?t.dirty===true:s==='clean'?t.dirty===false:s==='ahead'?t.ahead>0:!t.archive&&!t.available)))
    .sort((a,b)=>{if(a.pinned!==b.pinned)return a.pinned?-1:1;if(a.isMainWorktree!==b.isMainWorktree)return a.isMainWorktree?-1:1;const name=comparer.compare(a.branchLabel,b.branchLabel)||comparer.compare(a.path,b.path);if(selected.sort==='branch-desc')return -name;if(selected.sort==='problems')return a.rank-b.rank||name;if(selected.sort.startsWith('commit-'))return a.time===null||b.time===null?a.time===b.time?name:a.time===null?1:-1:(selected.sort==='commit-new'?b.time-a.time:a.time-b.time)||name;return name;});
}
