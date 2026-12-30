'use strict'

async function confirmModuleClose({id,name,op,resume,services=[]}){
  let accepted=false
  try{
    if(!busy||!online||$('dialog').open)return
    const units=services.length>0
    const action=units?(op==='communityUninstall'?tr('community.stopRemove'):tr('community.stopUpgrade')):
      op==='communityUninstall'?tr('community.closeRemove'):
      op==='communityUpgrade'?tr('community.closeUpgrade'):tr('community.closeInstall')
    const reason=units?tr('community.closeUnits'):tr('community.closeReason')
    const list=units?'<b>'+esc(tr('community.activeUnits'))+'</b><ul>'+
      services.map(service=>'<li>'+esc(service)+'</li>').join('')+'</ul>':''
    const body='<div class="modulePrompt" id="moduleClosePrompt"><p>'+esc(reason)+'</p>'+list+
      (resume?'<p>'+esc(tr('community.closeResume'))+'</p>':'')+'</div>'
    const title=units?tr('community.closeUnitsTitle'):tr('community.closeTitle')
    const answer=dialog(title.replace('{0}',()=>name),body,action,false,true)
    $('moduleClosePrompt').dataset.prompt=id
    accepted=!!(await answer)&&online&&busy
  }finally{
    await call('moduleCloseAnswer',{id,accepted})
  }
}

const moduleFilter={query:'',mode:'all',category:'',ai:'',sort:'stars',reverse:false}
const moduleNumbers=new Intl.NumberFormat(uiLocale)
const moduleOrder=new Intl.Collator(uiLocale,{numeric:true,sensitivity:'base'})
const moduleLink=(repo,caption,suffix='')=>`<a target="_blank" rel="noopener noreferrer" title="${tr('community.openOnGithub')}" href="https://github.com/`+esc(repo+suffix)+'">'+esc(caption)+' '+icon('external')+'</a>'
// Keep one mark per tool family even if multiple models or commits are credited.
function moduleAiFamily(tool){
  switch(tool.split(' ')[0]){
    case 'Claude':return 'claude'
    case 'OpenAI':return tool==='OpenAI Codex'?'codex':'openai'
    case 'ChatGPT':return 'openai'
    case 'GitHub':return tool==='GitHub Copilot'?'githubcopilot':'ai'
    case 'Cursor':return 'cursor'
    case 'Mistral':return 'mistral'
    case 'Devin':return 'devin'
    case 'Hermes':return 'hermesagent'
    case 'OpenCode':return 'opencode'
    case 'GLM':return 'zai'
    default:return tool.startsWith('GPT-')?'openai':'ai'
  }
}
function moduleAiBadge(m){
  if(m.aiAssisted!==true)return ''
  const groups=new Map()
  for(const {tool,artwork} of m.aiSources||[]){
    if(!tool)continue
    const family=moduleAiFamily(tool)
    if(!groups.has(family))groups.set(family,new Set())
    groups.get(family).add(artwork?tool+' ('+tr('community.aiArtwork')+')':tool)
  }
  if(!groups.size)groups.set('ai',new Set([tr('community.aiUnnamed')]))
  const label=tr('community.aiUsed')
  const marks=[...groups].map(([family,names])=>{
    const paths=moduleAiMarks[family]
    const mark=paths?'<svg viewBox="0 0 24 24" fill="currentColor" fill-rule="evenodd">'+paths+'</svg>':tr('community.aiShort')
    return '<span class="moduleAiIcon" data-ai-family="'+family+'" title="'+esc([...names].join(', '))+'">'+mark+'</span>'
  })
  const hint=[label,...[...groups.values()].map(names=>[...names].join(', '))].join(' · ')
  return '<span data-module-ai role="img" aria-label="'+esc(hint)+'">'+marks.join('')+'</span>'
}
function moduleMode(m){
  return !m.package||m.package.removalOnly?'manual':m.package.kind?.startsWith('wizard')?'wizard':'auto'
}
function filteredModules(items,filter,managed=new Set()){
  const {query,mode,category,sort,reverse}=filter
  const words=query.toLowerCase().trim().split(/\s+/)
  return items.filter(m=>{
    if(mode==='installed'?!managed.has(m.repo):mode!=='all'&&mode!==moduleMode(m))return false
    if(category&&m.category!==category)return false
    if(filter.ai && (m.aiAssisted===true)!==(filter.ai==='used'))return false
    const text=[m.name,m.repo,m.summary,m.category,m.package?.file,m.aiSources?.map(s=>s.tool).join(' ')].join(' ').toLowerCase()
    return words.every(w=>text.includes(w))
  }).sort((a,b)=>{
    const compare=moduleOrder.compare(a.name,b.name)||moduleOrder.compare(a.repo,b.repo)
    if(sort==='name')return reverse?-compare:compare
    if(a[sort]==null||b[sort]==null)return Number(a[sort]==null)-Number(b[sort]==null)||compare
    return (reverse?a[sort]-b[sort]:b[sort]-a[sort])||compare
  })
}

// Guides are text from the active catalog. Backticks mark copyable snippets.
function guideText(text){
  return esc(text).replace(/«[^»]+»|\x60([^\x60]+)\x60/g,(token,snippet)=>snippet?
    `<button type="button" class="moduleCopy" title="${tr('community.copy')}" aria-label="${tr('community.copy')} ${snippet}"><code>${snippet.replace(/\S+/g,'<span>$&</span>')}</code>${icon('copy')}</button>`:
    '<b>'+token+'</b>')
}
async function copyGuideSnippet(button){
  const code=button.querySelector('code')
  try{
    await navigator.clipboard.writeText(code.textContent)
    button.classList.add('copied')
    button.title=tr('community.copied')
    button.querySelector('svg').outerHTML=icon('check')
    setTimeout(()=>{
      button.classList.remove('copied')
      button.title=tr('community.copy')
      button.querySelector('svg').outerHTML=icon('copy')
    },1800)
  }catch{
    if(!button.isConnected)return
    window.getSelection().selectAllChildren(code)
    button.closest('.moduleGuide').querySelector('[role=status]').textContent=tr('community.textSelectedPressCtrlCTo')
  }
}
function showModuleGuide(m){
  if(!m.guide)return
  const box=$('dialog')
  if(box.open){
    box.addEventListener('close',()=>setTimeout(()=>showModuleGuide(m),0),{once:true})
    return
  }
  const steps=m.guide.steps.map(step=>'<li>'+guideText(step)+'</li>').join('')
  dialog(`${tr('community.howToEnable')} `+m.name,`<div class="modulePrompt moduleGuide">
    <ol>${steps}</ol><div class="moduleGuideNote">${icon('info')}<div>${guideText(m.guide.note)}</div></div>
    <div role="status"></div></div>`)
  const ref=m.package.source||m.package.tag
  const file=m.guide.document.split('/').map(encodeURIComponent).join('/')
  const docs=moduleLink(m.repo,tr('community.detailsOnGithub'),'/blob/'+encodeURIComponent(ref)+'/'+file)
  box.querySelector('.dialogbar').insertAdjacentHTML('afterbegin',docs)
  box.querySelector('.dialogbar button').focus({preventScroll:true})
  box.querySelectorAll('.moduleCopy').forEach(button=>button.onclick=()=>copyGuideSnippet(button))
}

// Coalesce a startup check and a manual refresh. The service validates the
// signature and installs only a catalog compatible with this Commander build.
let moduleFeedPending=null,moduleFeedLast=null
// The revision encodes a UTC calendar day (YYYYMMDD) and its publication
// number. Keep the original integer on the wire and the same day in every zone.
function moduleFeedDate(revision){
  const parts=/^(\d{4})(\d{2})(\d{2})(\d{2})$/.exec(revision)
  if(!parts||parts[4]==='00')return '—'
  const [,year,month,day,number]=parts
  const date=uiLocale.startsWith('ru')?day+'.'+month+'.'+year:year+'-'+month+'-'+day
  return number==='01'?date:date+' ('+Number(number)+')'
}
function moduleFeedLabel(revision){
  return tr('moduleFeed.revision').replace('{0}',moduleFeedDate(revision))
}
function moduleFeedNotice(state){
  return tr('moduleFeed.'+state.status)+(state.status==='updated'||state.status==='rollback'?' · '+moduleFeedLabel(state.revision):'')
}
function moduleFeedRequest(op='moduleFeedCheck',args={}){
  if(moduleFeedPending)return moduleFeedPending
  moduleFeedPending=call(op,args).then(state=>{
    moduleFeedLast=state
    window.dispatchEvent(new CustomEvent('moduleFeedChange',{detail:state}))
    if(state.status==='updated'||state.status==='rollback')
      notify(moduleFeedNotice(state),false,null,{label:tr('moduleFeed.changes'),run:()=>showModuleFeed().catch(report)})
    return state
  }).finally(()=>{moduleFeedPending=null})
  return moduleFeedPending
}
function scheduleModuleFeedCheck(){
  function check(){
    if(moduleFeedLast||moduleFeedPending)return
    if(busy||document.querySelector('dialog[open]:not(:has(.moduleFeedInfo))')){setTimeout(check,2000);return}
    moduleFeedRequest().catch(()=>{}) // Offline startup keeps the last verified copy.
  }
  setTimeout(check,6500)
}
function moduleFeedBody(state){
  const counts=tr('moduleFeed.counts').replace('{0}',state.total).replace('{1}',state.automatic)
  const checked=state.checked?tr('moduleFeed.checked')+' '+new Date(state.checked).toLocaleString(uiLocale):''
  const changes=(state.changes||[]).map(line=>'<li>'+esc(line)+'</li>').join('')
  const status='<p>'+esc(tr('moduleFeed.'+state.status))+'</p>'
  const sync=state.sync&&state.sync!=='idle'?'<p>'+esc(tr('moduleFeed.sync.'+state.sync))+'</p>':''
  return '<b>'+esc(moduleFeedLabel(state.revision))+'</b>'+
    '<p>'+esc(counts)+'</p><div role="status">'+status+sync+
    (checked?'<small>'+esc(checked)+'</small>':'')+'</div>'+
    (changes?'<b>'+esc(tr('moduleFeed.changes'))+'</b><ul>'+changes+'</ul>':'')+
    (state.paused&&state.status!=='paused'?'<p>'+esc(tr('moduleFeed.paused'))+'</p>':'')
}
async function showModuleFeed(){
  const box=$('dialog')
  if(box.open||busy)return
  let state=await (moduleFeedPending??call('moduleFeedStatus'))
  if(box.open||busy)return
  const answer=dialog(tr('moduleFeed.title'),'<div class="modulePrompt moduleFeedInfo"></div>',tr('moduleFeed.resume'))
  const body=box.querySelector('.moduleFeedInfo'),action=box.querySelector('[value=yes]'),cancel=box.querySelector('[value=no]')
  const route=history[position]
  let timer
  function render(info){
    state=info
    body.innerHTML=moduleFeedBody(info)
    action.hidden=!info.paused&&info.previousRevision==null
    action.textContent=info.paused?tr('moduleFeed.resume'):tr('moduleFeed.revert').replace('{0}',moduleFeedDate(info.previousRevision))
    cancel.textContent=tr(action.hidden?'index.close':'index.cancelDialog')
    clearTimeout(timer)
    if(info.sync==='pending'&&online)timer=setTimeout(poll,2000)
  }
  // Reading local progress never starts another headset transfer or network check.
  async function poll(){
    const visible=()=>box.open&&body.isConnected&&online&&history[position]===route
    if(!visible())return
    const info=await call('moduleFeedStatus').catch(()=>null)
    if(!visible()||!info||info.revision!==state.revision)return
    if(info.sync==='pending')timer=setTimeout(poll,2000)
    else render(info)
  }
  const changed=event=>render(event.detail)
  window.addEventListener('moduleFeedChange',changed)
  render(state)
  cancel.focus({preventScroll:true})
  const accepted=await answer
  clearTimeout(timer)
  window.removeEventListener('moduleFeedChange',changed)
  if(!accepted||busy||moduleFeedPending||action.hidden)return
  const {revision,previousRevision,paused}=state
  if(!paused&&!await dialog(action.textContent+'?',esc(tr('moduleFeed.confirm')),tr('moduleFeed.confirmAction'),false,true))return
  if(busy||moduleFeedPending)return
  const result=await (paused?moduleFeedRequest('moduleFeedResume',{revision}):
    moduleFeedRequest('moduleFeedRollback',{revision,previousRevision}))
  if(!['updated','rollback'].includes(result.status))notify(moduleFeedNotice(result))
}

async function communityPage(ctx){
  let catalog,refreshing=false
  ctx.listen(window,'moduleFeedChange',({detail})=>{
    if(!refreshing&&detail.revision!==catalog?.revision)renderTool('community')
    else if(catalog)feedLabel()
  })
  catalog=await call('community')
  if(!ctx.live())return
  const f=moduleFilter
  const groups={[tr('community.plugins')]:'plug',[tr('community.desktop')]:'pc',[tr('community.monitoring')]:'stats',[tr('community.power')]:'battery',
    [tr('community.inputAndControls')]:'game',[tr('community.tracking')]:'eye',[tr('community.mixedReality')]:'vr',[tr('community.audioAndVoice')]:'audio',
    [tr('community.media')]:'play',[tr('community.streamingAndRecording')]:'wifi',[tr('community.graphics')]:'grid',[tr('community.apps')]:'android',[tr('index.system')]:'settings'}
  const number=n=>n==null?'—':moduleNumbers.format(n)
  const date=value=>new Date(value).toLocaleDateString(uiLocale)
  ctx.html(`<div id="community">
    <div class="moduleNav"><div id="moduleModes"></div>
      <button id="moduleUpdate" class="gray">${icon('refresh')} ${tr('community.refreshCatalog')}</button></div>
    <div class="moduleFilters">
      <label>${icon('search')}<input type="search" id="moduleQuery" placeholder="${tr('community.searchModulesAndAuthors')}" aria-label="${tr('community.searchModulesAndAuthors')}"></label>
      <select id="moduleCategory" aria-label="${tr('community.moduleCategory')}"></select>
      <select id="moduleAi" aria-label="${tr('community.aiLabel')}" title="${tr('community.aiHelp')}">
        <option value="">${tr('community.aiAll')}</option>
        <option value="used">${tr('community.aiUsed')}</option>
        <option value="unknown">${tr('community.aiUnknown')}</option>
      </select>
      <div><select id="moduleSort" aria-label="${tr('community.sortModules')}">
        <option value="stars">${tr('community.byStars')}</option><option value="downloads">${tr('community.byDownloads')}</option><option value="name">${tr('community.byName')}</option>
      </select><button class="gray" id="moduleDirection"></button></div>
    </div>
    <div class="moduleInfo"><span id="moduleCount"></span>
      <button class="text-btn" id="moduleScan" ${online?'':'hidden'}>${icon('refresh')} ${tr('community.scanHeadset')}</button>
      <button class="text-btn" id="moduleFeed" aria-haspopup="dialog"></button>
      <button class="text-btn" id="moduleHelp">${icon('info')} ${tr('community.aboutTheCatalog')}</button></div>
    <div id="moduleStatus" role="status" hidden></div>
    <div id="moduleRows"></div>
  </div>`)
  let stop=false,managed=new Map(),scanning=false
  const feed=$('moduleFeed')
  function feedLabel(){
    const state=moduleFeedLast
    const warn=state&&['offline','invalid','incompatible','busy'].includes(state.status)
    const suffix=state?.paused?tr('moduleFeed.pausedLabel'):warn?tr('moduleFeed.issue'):tr('moduleFeed.changes')
    feed.textContent=moduleFeedLabel(catalog.revision)+' · '+suffix
    feed.classList.toggle('feedWarning',!!warn)
    feed.title=state?moduleFeedNotice(state):tr('moduleFeed.title')
  }
  feedLabel()
  feed.onclick=()=>showModuleFeed().catch(report)
  const scan=$('moduleScan')
  const query=$('moduleQuery'),categories=$('moduleCategory'),sort=$('moduleSort'),direction=$('moduleDirection')
  const update=$('moduleUpdate'),status=$('moduleStatus'),rows=$('moduleRows'),modes=$('moduleModes')
  const ai=$('moduleAi')
  ai.value=f.ai
  query.value=f.query
  sort.value=f.sort
  function tabs(){
    const options=[['all',tr('community.allModules'),catalog.items.length]]
    for(const [key,name] of [['auto',tr('community.automaticInstall')],['wizard',tr('community.setupWizard')],['manual',tr('community.manual')]]){
      options.push([key,name,catalog.items.filter(m=>moduleMode(m)===key).length])
    }
    if(online)options.push(['installed',tr('community.onHeadset'),[...managed.values()].filter(s=>s.source!=='conflict').length])
    else if(f.mode==='installed')f.mode='all'
    history[position]=f.mode==='all'?'tool:community':'tool:community:'+f.mode
    highlightShortcut(history[position])
    modes.innerHTML=options
      .map(([id,title,count])=>`<button data-module-mode="${id}" aria-pressed="${f.mode===id}">${title} <span>${count}</span></button>`).join('')
    const list=[...new Set(filteredModules(catalog.items,{...f,query:'',category:'',ai:''},managed).map(x=>x.category))].sort(moduleOrder.compare)
    categories.innerHTML=`<option value="">${tr('community.allCategories')}</option>`+list.map(x=>'<option>'+esc(x)+'</option>').join('')
    if(!list.includes(f.category))f.category=''
    categories.value=f.category
  }
  function draw(){
    const data=filteredModules(catalog.items,f,managed).filter(m=>f.mode!=='installed'||managed.get(m.repo)?.source!=='conflict')
    const ascending=(f.sort==='name')!==f.reverse
    direction.title=ascending?tr('community.ascendingReverseOrder'):tr('community.descendingReverseOrder')
    direction.setAttribute('aria-label',direction.title)
    direction.innerHTML='<span class="'+(ascending?'':'descending')+'">'+icon('up')+'</span>'
    $('moduleCount').textContent=`${tr('app.showing')} `+data.length+` ${tr('app.of')} `+catalog.items.length+(online?'':` ${tr('community.connectAHeadsetToInstall')}`)
    rows.innerHTML=data.map(m=>{
      const pkg=m.package,repo=esc(m.repo),title=esc(m.name)
      const stars=number(m.stars),loads=(m.approximate?'≈ ':'')+number(m.downloads)
      const state=managed.get(m.repo),installed=!!state?.canRemove
      const wizard=pkg?.kind?.startsWith('wizard')&&state?.state!=='legacy'
      const badge=state?({managed:'Frame Commander',external:tr('community.externalInstallation'),system:tr('community.systemInstallation'),
        detected:tr('community.detected'),ambiguous:tr('community.unknownVariant'),conflict:tr('community.reviewRequired')}[state.source]||tr('community.onHeadset')):
        pkg?.removalOnly?tr('app.unavailable'):wizard?tr('community.setupWizard'):tr('community.automaticInstall')
      const action=installed?(wizard?tr('community.removeWizard'):tr('app.delete')):wizard?tr('community.prepare'):tr('index.install')
      const hint=state?.state==='legacy'?tr('community.videoLegacy'):
        state?.source==='conflict'?tr('community.onlySomeFilesMatchedOrMultiple'):
        state?.source==='ambiguous'?tr('community.severalProjectsShareThisDriverAutomatic'):
        state?.source==='system'?tr('community.installedSystemWideUseTheSystem'):
        state?.helperMismatch&&pkg?.kind==='frameorec'?state.version+' · '+tr('community.recorderMismatch'):
        state?.helperMismatch?state.version+' · '+tr('community.videoHelperMismatch'):
        state?.selfUpdating?state.version+' · '+(pkg?.kind==='frameorec'?tr('community.recorderUpdates'):tr('community.videoUpdates')):
        state?.source==='detected'?tr('community.followTheAuthorSInstructions')+(wizard?` ${tr('community.orUseTheWizardOnThe')}`:'.'):
        state?.state==='wizard'?tr('community.wizardReady')+(state.found?.length?` ${tr('community.appFilesAlsoFound')}`:'.'):
        state?.state==='partial'?tr('community.incompleteInstallationYouCanRemoveThe'):
        state?(state.version?`${tr('community.installed')} `+state.version:tr('community.unknownVersion'))+({current:` ${tr('community.upToDate')}`,newer:` ${tr('community.newerThanTheCatalogVersion')}`,
          available:` ${tr('community.updateAvailable')}`,unknown:state.canUpdate?` ${tr('community.checkVersionBeforeUpdating')}`:` ${tr('community.seeAuthorSGuide')}`}[state.state]||''):''
      const disabled=!online||busy||scanning?'disabled':''
      const controls=pkg?.removalOnly&&!installed?'':pkg&&(installed||!state||wizard&&state.source==='detected')?
        (state?.canRepairSteam?`<button class="blue" data-module-repair-steam ${disabled}>${tr('community.videoAdd')}</button>`:'')+
        (state?.canUpdate?'<button class="blue" data-module-upgrade '+disabled+`>${tr('index.refresh')}</button>`:'')+
        `<button class="${installed||wizard?'gray':'blue'}" ${installed?'data-module-remove':'data-module-install'} ${disabled} title="${online?action:tr('community.connectYourHeadset')}">${action}</button><small>${pkg.source?tr('community.revision'):pkg.file.endsWith('.flatpak')?'Flatpak':pkg.file.endsWith('.apk')?'Lepton':tr('community.inCatalog')} · ${esc(pkg.tag)}</small>`:
        moduleLink(m.repo,tr('community.guide'),'#readme')
      return `<article data-module="${repo}" class="moduleItem ${wizard?'wizard':pkg?'supported':''}">
        <div class="moduleSymbol">${icon(groups[m.category]||'grid')}</div>
        <div class="moduleMain">
          <div class="moduleTitle"><b>${title}</b>${moduleAiBadge(m)}${pkg||state?'<span class="moduleBadge">'+badge+'</span>':''}</div>
          ${hint?'<div class="moduleDetected">'+esc(hint)+'</div>':''}
          <div class="moduleSummary">${esc(m.summary)}</div>
          ${m.manual?'<div class="moduleReason">'+esc(m.manual)+'</div>':''}
          <div class="moduleByline">${moduleLink(m.repo,'GitHub · '+m.repo)}<span>${esc(m.category)}</span>
            ${m.guide?'<button class="text-btn" data-module-guide>'+icon('info')+` ${tr('community.howToEnable')}</button>`:''}</div>
        </div>
        <div class="moduleStats">
          <span title="${tr('community.starsOnGithub')}" aria-label="${tr('community.githubStars')}, ${stars}">${icon('star')}${stars}</span>
          <span title="${tr('community.downloadsAcrossAllReleases')} ${date(m.checked||catalog.updated)}" aria-label="${tr('app.downloads')}, ${loads}">${icon('download')}${loads}</span>
          <button data-module-reload title="${tr('community.refreshStatsForThisProject')}" aria-label="${tr('community.refreshStats')} ${title}" ${refreshing?'disabled':''}>${icon('refresh')}</button>
        </div>
        <div class="moduleAction">${controls}</div>
      </article>`
    }).join('')||(f.mode==='installed'&&!f.query&&!f.category&&!f.ai?
      `<div class="moduleEmpty">${tr('community.noCatalogModulesFoundOnThe')}</div>`:
      `<div class="moduleEmpty">${tr('community.noMatchingModules')} <button class="text-btn" id="clearModules">${tr('community.clearFilters')}</button></div>`)
  }
  function message(text){
    status.hidden=!text
    status.textContent=text
  }
  async function refresh(selected){
    if(refreshing){stop=true;return}
    refreshing=true
    stop=false
    update.textContent=tr('community.stop')
    let count=0,skipped=0,limited=false
    try{
      if(!selected){
        message(tr('moduleFeed.checking'))
        const result=await moduleFeedRequest().catch(report)
        if(!ctx.live()||stop){message('');return}
        if(result&&!['updated','current','bundled'].includes(result.status))notify(moduleFeedNotice(result))
        const refreshed=result&&catalog.revision!==result.revision
        if(refreshed){
          catalog=await call('community')
          if(!ctx.live())return
          feedLabel()
          await readInstalled()
          if(!ctx.live())return
          tabs()
          draw()
          if(stop)return
        }
        if(result?.localOnly){message(moduleFeedNotice(result));return}
        message(tr('community.checkingFrameCommonsCatalog'))
        catalog=await call('communityUpdate')
        if(!ctx.live())return
        if(!refreshed)await readInstalled()
        if(!ctx.live())return
        tabs()
      }
      const list=selected?[selected]:filteredModules(catalog.items,f,managed).sort((a,b)=>
        Number(a.downloads!=null)-Number(b.downloads!=null)||Number(!!a.checked)-Number(!!b.checked)||
        (a.checked&&b.checked?Date.parse(a.checked)-Date.parse(b.checked):0))
      draw()
      for(const row of list){
        if(stop||!ctx.live())break
        message('GitHub · '+(count+skipped+1)+` ${tr('app.of')} `+list.length+' · '+row.name)
        const result=await call('communityUpdate',{repo:row.repo})
        if(!ctx.live())return
        if(result.unavailable)skipped++
        else{Object.assign(row,result.item);count++}
        if(result.limited&&count+skipped<list.length){limited=true;break}
      }
      message(`${tr('community.projectsUpdated')} `+count+` ${tr('app.of')} `+list.length+'.'+(skipped?` ${tr('community.unavailable')} `+skipped+'.':'')+
        (limited?` ${tr('community.approachingGithubRequestLimitContinueLater')}`:''))
    }catch(error){message(error.message+(count?` ${tr('community.projectsUpdated')} `+count+'.':''))}
    finally{
      refreshing=false
      if(ctx.live()){
        update.innerHTML=icon('refresh')+` ${tr('community.refreshCatalog')}`
        if(moduleFeedLast&&catalog.revision!==moduleFeedLast.revision)renderTool('community')
        else{feedLabel();draw()}
      }
    }
  }
  async function readInstalled(){
    if(!online||scanning)return
    scanning=true
    scan.disabled=true
    scan.textContent=tr('community.scanningHeadset')
    try{
      managed=new Map(Object.entries(await call('communityInstalled')))
      if(ctx.live())message('')
    }
    catch(e){if(ctx.live())message(`${tr('community.couldNotCheckInstalledModules')} `+e.message)}
    finally{
      scanning=false
      scan.disabled=false
      scan.innerHTML=icon('refresh')+` ${tr('community.scanHeadset')}`
    }
  }
  async function repairSteamShortcut(m){
    const state=managed.get(m.repo)
    if(!online||busy||scanning||!state?.canRepairSteam)return
    const action=tr('community.videoAdd'),revision=catalog.revision
    if(!await dialog(action+' · '+m.name+'?',`<p>${tr('community.videoRepair')}</p>`,action))return
    if(!ctx.live()||!online||busy||revision!==catalog.revision)return
    await toolJob('communityRepairSteam',{revision,repo:m.repo,sha256:m.package.sha256,stamp:state.stamp,confirmed:true},
      tr('community.videoAdded')+' · '+m.name)
    if(ctx.live())await readInstalled()
    if(ctx.live()){tabs();draw()}
  }
  async function changeModule(m,remove,upgrade){
    if(!online||busy||scanning||!m.package)return
    const pkg=m.package,plan=pkg.uninstall,state=managed.get(m.repo)
    const wizard=pkg.kind?.startsWith('wizard')&&state?.state!=='legacy'
    if(pkg.removalOnly&&!remove)return
    if((remove&&!state?.canRemove)||(upgrade&&!state?.canUpdate))return
    const button=remove?(wizard?tr('community.removeWizard'):tr('app.delete')):upgrade?tr('index.refresh'):wizard?tr('community.prepare'):tr('index.install')
    const kind=pkg.kind
    const launch=kind==='steam'||kind==='videoframevr'?tr('community.thisAddsTheModuleToYour'):
      kind==='wizard'?`${tr('index.onTheHeadsetOpen')} ~/`+pkg.keep+`/${tr('community.framecommanderDesktopTheScriptWillNot')}`:
      kind==='wizard-flatpak'?tr('community.onlyTheFlatpakWizardWillBe'):
      kind==='flatpak'?tr('community.thisInstallsFlatpakForTheCurrent'):
      kind==='script'||kind==='frameorec'?tr('community.theAuthorSInstallerWillRun'):
      kind==='plugin'?tr('community.pluginsWillBeCopiedToThe'):tr('community.componentsWillBeInstalledInYour')
    const cleanup=kind==='frameorec'?tr('community.recorderRemove'):state?.selfUpdating?tr('community.videoRemove'):wizard?tr('community.onlyThePreparedWizardWillBe'):
      plan.method==='flatpak'?tr('community.theFlatpakAppWillBeUninstalled'):
      state?.source==='external'?tr('community.closeTheModuleItWasInstalled'):
      tr('community.closeTheModuleFilesRecordedAt')
    const paths=remove?state.paths:upgrade&&!state.alternate?[...new Set([...state.paths,...plan.paths])]:upgrade?state.paths:plan.paths
    const entries=[...paths.map(x=>'~/'+x),...plan.services.filter(x=>!remove||paths.includes('.config/systemd/user/'+x)).map(x=>`${tr('community.service')} `+x)]
    if(plan.driver)entries.push(`${tr('community.steamvrDriver')} ~/`+plan.driver)
    if(remove?state.shortcut:plan.shortcut)entries.push(`${tr('community.steamShortcut')} `+(remove?state.shortcut:plan.shortcut))
    if(kind==='videoframevr'&&state?.state!=='legacy')entries.push(tr('community.steamShortcut')+' VideoFrameVR')
    if(plan.method==='flatpak')entries.push('Flatpak · '+pkg.args[0])
    const details='<details'+(state?.source==='external'?' open':'')+`><summary>${tr('community.filesAndComponents')}</summary><ul>`+entries.map(x=>'<li>'+esc(x)+'</li>').join('')+'</ul></details>'
    const keyboard=remove&&pkg.folder==='FullKeyboard'?`<p>${tr('community.ifYouEnabledStartupOrStreaming')}</p>`:''
    const shared=kind==='plugin'||plan.driver||['UTMTFTM','FrameFinger'].includes(pkg.folder)
    const manualClose=(remove||upgrade)&&!wizard&&shared?'<p>'+esc(tr('community.closeShared'))+'</p>':
      (remove||upgrade)&&pkg.entry.endsWith('.apk')?'<p>'+esc(tr('community.closeManually'))+'</p>':''
    const upgradeInfo=upgrade?`<p>${tr('community.closeTheModuleInstalledVersion')} ${esc(state.version||tr('community.unknown'))}${tr('community.catalogVersion')} ${esc(pkg.tag)}.</p>
        ${state.state==='unknown'?`<p>${tr('community.couldNotCompareVersionsTheCatalog')}</p>`:''}
        ${plan.method==='flatpak'?`<p>${tr('community.appDataWillStay')}</p>`:`<p>${tr('community.oldFilesAndFoldersWillMove')}</p>`}`:''
    const body=remove?`${keyboard}<p>${esc(cleanup)}</p>${details}`:upgradeInfo+
      `<p>${esc(pkg.file)} · ${size(pkg.bytes)}</p>
      <p>${tr('community.thePackageSha256WillBe')} ${esc(upgrade&&(state.alternate||kind==='steam')?tr('community.thisReplacesThePackageAtIts'):launch)}</p><p>${esc(pkg.notice)}</p>
      ${details}<p>${tr('community.continueOnlyIfYouTrustThe')}</p>`
    const revision=catalog.revision
    const yes=await dialog(button+' · '+m.name+'?',`<div class="modulePrompt"><p>${moduleLink(m.repo,m.repo)}</p>${manualClose}${body}</div>`,button,false,remove||upgrade)
    if(!yes||!ctx.live()||!online||busy||revision!==catalog.revision)return
    const result=remove?(wizard?tr('community.wizardRemoved'):tr('community.moduleRemoved')):upgrade?tr('community.moduleUpdated'):wizard?tr('community.wizardPrepared'):tr('community.moduleInstalled')
    const success=await toolJob(remove?'communityUninstall':upgrade?'communityUpgrade':'communityInstall',
      {revision,repo:m.repo,sha256:pkg.sha256,stamp:state?.stamp,confirmed:true},result+' · '+m.name)
    if(success&&!remove&&!upgrade&&m.guide)showModuleGuide(m)
    if(!ctx.live())return
    await readInstalled()
    if(ctx.live()){tabs();draw()}
  }
  query.oninput=()=>{f.query=query.value;draw()}
  ai.onchange=()=>{f.ai=ai.value;draw()}
  categories.onchange=()=>{f.category=categories.value;draw()}
  sort.onchange=()=>{f.sort=sort.value;f.reverse=false;draw()}
  direction.onclick=()=>{f.reverse=!f.reverse;draw()}
  modes.onclick=e=>{
    const button=e.target.closest('[data-module-mode]')
    if(button){f.mode=button.dataset.moduleMode;tabs();draw()}
  }
  rows.onclick=e=>{
    if(e.target.closest('#clearModules')){
      f.query=query.value='';f.ai=ai.value='';f.category='';f.mode='all';tabs();draw();return
    }
    const repo=e.target.closest('[data-module]')?.dataset.module
    if(!repo)return
    const selected=catalog.items.find(m=>m.repo===repo)
    if(e.target.closest('[data-module-repair-steam]'))repairSteamShortcut(selected).catch(report)
    if(e.target.closest('[data-module-guide]'))showModuleGuide(selected)
    if(e.target.closest('[data-module-reload]'))refresh(selected)
    if(e.target.closest('[data-module-install],[data-module-remove],[data-module-upgrade]'))
      changeModule(selected,!!e.target.closest('[data-module-remove]'),!!e.target.closest('[data-module-upgrade]')).catch(report)
  }
  scan.onclick=async()=>{if(busy||scanning)return;await readInstalled();if(ctx.live()){tabs();draw()}}
  update.onclick=()=>refresh(null)
  $('moduleHelp').onclick=()=>dialog(tr('app.communityModules'),`<div class="modulePrompt">
    <p>${tr('community.catalogDated')} ${moduleFeedDate(catalog.revision)} ${tr('community.isAvailableOfflineSourcesIncludeGithub')}, ${moduleLink('frame-commons/catalog','Frame Commons')} ${tr('community.and')} ${moduleLink('kosantosbik/awesome-steam-frame','Awesome Steam Frame')}.</p>
    <p>${tr('community.starsShowGithubPopularityDownloadsCount')} ≈ ${tr('community.meansARoundedEstimateADash')}</p>
    <p>${tr('community.aiHelp')}</p>
    <p>${tr('community.refreshCatalogFindsNewModulesIn')}</p>
    <p>${tr('community.automaticInstallationUsesASpecificRelease')}</p>
    <p>${tr('community.aQuickGuideOpensAfterAutomatic')}</p>
    <p>${tr('community.scanHeadsetChecksKnownFilesServices')}</p>
    <p>${tr('community.updateInstallsTheVerifiedPackageFrom')}</p></div>`)
  await readInstalled()
  if(!ctx.live())return
  tabs()
  draw()
}
