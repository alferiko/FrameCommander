'use strict'

const byId = id => document.getElementById(id)
const locale = document.documentElement.lang
const results = byId('results')
const query = byId('q')
const category = byId('category')
const method = byId('method')
const sort = byId('sort')
const tabs = [...document.querySelectorAll('[data-view]')]
const languages = [...document.querySelectorAll('[data-lang]')]
const collator = new Intl.Collator(locale, {numeric:true, sensitivity:'base'})
const normalize = text => text.toLowerCase().replace(/ё/g,'е').normalize('NFKD')
  .replace(/\p{M}/gu,'').replace(/[^\p{L}\p{N}]+/gu,' ').trim()
const entries = [...results.children].map(element => {
  const name = element.querySelector('h2').textContent
  // Index model names even when the source panel is closed. Skip repeated link and fork labels.
  const parts = element.querySelectorAll('.heading h2, .category, .heading small, .about > p, .source, .aiTool')
  const text = normalize([...parts].map(node=>node.textContent).join(' ')+' '+element.dataset.alias)
  return {element, name, text, compact:text.replaceAll(' ',''), ...element.dataset}
})
// The catalog and the site assets may arrive in different Pages builds.
const ai = entries.some(item=>item.ai) ? byId('ai') : null
if(ai)ai.hidden=false
const fields = [category,method,ai,sort].filter(Boolean)
let view = 'all'
let orderedBy = ''

function render(){
  const words = normalize(query.value).split(' ')
  for(const tab of tabs)tab.setAttribute('aria-pressed',String(tab.dataset.view===view))
  if(orderedBy!==sort.value){
    orderedBy=sort.value
    entries.sort((a,b)=>{
      const diff = orderedBy==='stars' ? b.stars-a.stars : orderedBy==='downloads' ? b.loads-a.loads : 0
      return diff || collator.compare(a.name,b.name)
    })
    results.replaceChildren(...entries.map(item=>item.element))
  }
  let count=0
  for(const item of entries){
    const show = (view==='all'||item.stage===view) && (!category.value||category.value===item.cat) &&
      (!method.value||method.value===item.method) && (!ai?.value||ai.value===item.ai) &&
      words.every(word=>item.text.includes(word)||item.compact.includes(word))
    item.element.hidden=!show
    if(show)count++
  }
  byId('matches').textContent=count
  byId('empty').hidden=count>0
  const params=new URLSearchParams()
  if(query.value.trim())params.set('q',query.value.trim())
  if(view!=='all')params.set('view',view)
  if(category.value)params.set('category',category.value)
  if(method.value)params.set('method',method.value)
  if(ai?.value)params.set('ai',ai.value)
  if(sort.value!=='stars')params.set('sort',sort.value)
  byId('reset').hidden=!params.size
  const search=params.size?'?'+params:''
  for(const link of languages)link.search=search
  if(location.search!==search){
    try { history.replaceState(null,'',location.pathname+search) } catch {}
  }
}

function restore(){
  const params=new URLSearchParams(location.search)
  query.value=(params.get('q')||'').slice(0,query.maxLength)
  view=tabs.find(tab=>tab.dataset.view===params.get('view'))?.dataset.view||'all'
  for(const field of fields){
    field.value=params.get(field.id)||''
    if(field.selectedIndex<0)field.selectedIndex=0
  }
  render()
}

for(const tab of tabs)tab.onclick=()=>{view=tab.dataset.view;render()}
for(const field of fields)field.onchange=render
query.oninput=render
byId('reset').onclick=()=>{
  query.value=''
  view='all'
  for(const field of fields)field.selectedIndex=0
  render()
  query.focus()
}
for(const link of languages)link.addEventListener('click',()=>{
  try { localStorage.setItem('frame.language',link.dataset.lang) } catch {}
})
window.addEventListener('popstate',restore)
restore()
byId('filters').hidden=false
