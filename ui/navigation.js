'use strict'

// The tools directory, tabs and shortcut picker share these destinations and labels.
const toolsByGroup=[
  [tr('controls.displayAndInput'),[
    ['share','vr',tr('controls.obsAndDiscord'),tr('controls.headsetMirrorWithAudioBroadcastWindow')],
    ['desktopVR','pc',tr('controls.pcScreenAndMiracast'),tr('controls.viewYourMonitorOrPhoneScreen')],
    ['movies','file',tr('controls.vr180360Video'),tr('controls.panoramicVideoFromYourPcOr')],
    ['pad','linux',tr('controls.keyboardAndTouchpad'),tr('controls.typingClipboardKeyboardShortcutsT')],
    ['shots','file',tr('controls.screenshotsAndRecordings'),tr('controls.previewRecordWithAudioAndExport')],
    ['autoSync','download',tr('controls.autoCopy'),tr('controls.saveScreenshotsAndVideosNextTo')]]],
  [tr('controls.appsAndFiles'),[
    ['linuxApps','linux','Flatpak',tr('controls.installAndManageLinuxApps')],
    ['transfer','folder',tr('controls.fileTransfer'),tr('controls.dragAndDropFilesOntoThe')]]],
  [tr('controls.diagnosticsAndRecovery'),[
    ['backup','history',tr('controls.backups'),tr('controls.gameSavesSettingsVerificationAndRestore')],
    ['powerReport','battery',tr('controls.powerMeasurements'),tr('controls.repeatableBatteryTemperatureAndFanMeasurements')],
    ['wireless','wifi',tr('controls.wirelessAdapter'),tr('controls.directValveLinkFrequencyAndDriver')],
    ['storage','stats',tr('index.storage'),tr('controls.headsetMemoryAndDiskUsage')]]]
]
const steamTools={getgames:tr('tools.steamLibrary'),steamStore:tr('tools.steamStore'),sideloaded:tr('catalog.addedGames')}
const androidTools={appStore:tr('tools.catalog'),androidLibrary:tr('app.installedTab'),androidSettings:tr('tools.androidDisplay')}
const toolPages = new Map([
  ['community',tr('app.communityModules')],
  ...toolsByGroup.flatMap(([,items])=>items.map(([id,,name])=>[id,name])),
  ...Object.entries(steamTools), ...Object.entries(androidTools), ['metaLibrary',tr('app.metaStore')], ['view',tr('app.streaming')]
])
const categories = {all:tr('app.all'),load:tr('app.load'),temp:tr('app.temperatures'),iio:'IIO',wifi:'Wi-Fi',clock:tr('app.clockSpeeds'),power:tr('app.powerAndFans'),memory:tr('app.memory'),io:tr('app.iO'),system:tr('index.system')}

// Settings store only stable identifiers. Neither custom captions nor user-provided
// commands are interpreted as navigation targets.
const shortcutGroups=[
  [tr('index.headset'),[
    ['page:stats','stats',tr('app.metrics')],
    ['page:control:settings','settings',tr('controls.headsetSettings')],
    ['page:control:tools','grid',tr('app.tools')],
    ['page:control:system','power',tr('index.system')],
    ['tool:view','eye',toolPages.get('view')],
    ['act:links','plug',tr('index.switchConnection')],
    ['act:phone','wifi',tr('controls.phoneControl')],
    ['page:terminal','linux',tr('index.console')]]],
  [tr('index.files'),[
    ['page:files','folder',tr('index.files')],
    ['place:pc','pc',tr('app.thisPc')],
    ['place:home','home',tr('app.documents')],
    ['place:downloads','download',tr('app.downloads')],
    ['place:logs','folder',tr('app.steamLogs')],
    ['place:games','game',tr('app.devkitFolder')]]],
  [tr('index.games'),[
    ['page:games','game',tr('index.gamesOnHeadset')],
    ['page:games:running','play',tr('settings.runningGames')],
    ['page:installer','addfolder',tr('index.installGames')],
    ['tool:getgames','grid',steamTools.getgames],
    ['tool:steamStore','search',steamTools.steamStore],
    ['tool:sideloaded','game',steamTools.sideloaded],
    ['tool:metaLibrary','vr',toolPages.get('metaLibrary')],
    ['act:framePort','refresh',tr('app.frameportDatabaseUpdates')]]],
  ['Android',[
    ['tool:appStore','android',tr('settings.androidCatalog')],
    ['tool:androidLibrary','grid',tr('settings.androidLibrary')],
    ['tool:androidSettings','settings',androidTools.androidSettings]]],
  ...toolsByGroup.map(([title,items])=>[title,items.map(([id,img,label])=>['tool:'+id,img,label])]),
  [tr('index.headsetMetrics'),Object.entries(categories).filter(([id])=>id!=='all')
    .map(([id,name])=>['page:stats:'+id,id==='wifi'?'wifi':'stats',id==='wifi'?tr('settings.wifi'):name])],
  [tr('index.modules'),[
    ['tool:community','grid',toolPages.get('community')],
    ['tool:community:installed','vr',tr('settings.installedModules')],
    ['tool:community:auto','download',tr('settings.autoModules')],
    ['tool:community:wizard','settings',tr('settings.guidedModules')],
    ['tool:community:manual','file',tr('settings.manualModules')]]],
  ['Frame Commander',[
    ['act:speedTest','stats',tr('speed.title')],
    ['act:log','history',tr('index.eventLog')],
    ['act:guide','info',tr('app.sshSetup')],
    ['act:fingerprint','lock',tr('app.sshHostKey')],
    ['act:commanderSettings','settings',tr('settings.commander')],
    ['act:about','info',tr('app.about')]]]
]
const quickLinks=new Map(shortcutGroups.flatMap(([,items])=>items.map(([id,img,label])=>{
  const split=id.indexOf(':')
  return [id,[img,label,'data-'+id.slice(0,split)+'="'+id.slice(split+1)+'"']]
})))
const defaultShortcuts=['page:stats','page:control:tools','place:pc','place:home','place:downloads','place:logs','tool:view']
let shortcutIds=defaultShortcuts,languageSelected=false,lightMonitoring=false
function readShortcuts(ids){
  if(!Array.isArray(ids))return defaultShortcuts
  const valid=[...new Set(ids.filter(id=>quickLinks.has(id)))]
  return ids.length&&!valid.length?defaultShortcuts:valid
}

// A language change reloads this document but keeps the same window and SSH connection.
let companionSession=0, companionPending=null, refreshCompanionSettings=null
let companionAutoStart=true,companionSharing=true,companionLink='off'
function showCompanionLink(state){
  companionLink=state||'off'
  const hint=$('companionLinkStatus')
  if(hint){
    hint.hidden=companionLink==='off'
    hint.textContent=hint.hidden?'':tr('companion.link.'+companionLink)
  }
}
const companionHandled=key=>'companionHandled.'+key
const companionSeen=key=>'companionOffered.'+key
function companionConnectionChanged(){
  const session=++companionSession
  // Only a new SSH connection or transport switch clears a finished attempt.
  if(!online||connecting)sessionStorage.removeItem('companionUpdateAttempt')
  if($('dialog').open&&$('companionOffer'))$('dialog').close('no')
  if($('dialog').open)refreshCompanionSettings?.()
  if(online)offerCompanion(session).catch(error=>{
    if(session===companionSession)logEvent(error.message,true)
  })
}
async function changeCompanion(op,key,previous){
  if(!online||connecting||disconnecting||busy||powerPending)throw new Error(tr('settings.busy'))
  if(op!=='companionAutoStart'&&op!=='companionAutoUpdate')sessionStorage.setItem(companionHandled(key),'1')
  busy=true
  sync()
  try{
    companionPending=call(op,op==='companionUninstall'?{key,previous}:{key})
    return await companionPending
  }finally{
    companionPending=null
    busy=false
    sync()
  }
}
// A manual exit, a language reload or a change of transport must not relaunch the panel.
async function startInstalledCompanion(state,current,blocked){
  const key=state.key,handled=companionHandled(key)
  if(state.running){sessionStorage.setItem(handled,'1');return}
  if(state.declined||state.updateAvailable||state.headsetAutostart||state.autostartDisabled)return
  // Only retry while SteamVR itself is still starting. Never loop on a failed overlay.
  for(const delay of [0,3000,6000,10000,15000,20000]){
    if(delay)await new Promise(resolve=>setTimeout(resolve,delay))
    if(!current()||!companionAutoStart||sessionStorage.getItem(handled))return
    while(current()&&blocked())await new Promise(resolve=>setTimeout(resolve,500))
    if(!current()||!companionAutoStart||sessionStorage.getItem(handled))return
    const result=await changeCompanion('companionAutoStart',key)
    if(result.running||result.skipped||!result.waitingForVR){
      sessionStorage.setItem(handled,'1')
      if(current()&&!result.running&&!result.skipped)logEvent(tr('companion.startFailed'),true)
      return
    }
  }
  if(current())logEvent(tr('companion.installedHint'),true)
}
async function offerCompanion(session){
  const current=()=>session===companionSession&&online&&!disconnecting
  const blocked=()=>connecting||busy||inspecting||powerPending||releasePending||releaseQuery||
    !$('menu').hidden||document.querySelector('dialog[open]')
  let retryKey
  while(current()){
    if(blocked()){
      await new Promise(resolve=>setTimeout(resolve,500))
      continue
    }
    let state=await call('companionStatus')
    if(!current()||!state.key||!state.available)return
    if(retryKey&&(state.key!==retryKey||state.installed!==true))return
    if(state.installed===true){
      if(!state.declined&&state.autoUpdateAvailable){
        if(blocked())continue
        const key=state.key
        if(sessionStorage.getItem('companionUpdateAttempt')===key)return
        if(state.running)sessionStorage.setItem(companionHandled(key),'1')
        sessionStorage.setItem('companionUpdateAttempt',key)
        try{
          state=await changeCompanion('companionAutoUpdate',key)
        }catch(error){
          if(current())notify(error.message,true)
          return
        }
        if(!current()||state.key!==key||!state.available||!state.installed||state.declined)return
        if(state.deferred){
          // Release the UI and recheck the device, installation and user choice before retrying.
          sessionStorage.removeItem('companionUpdateAttempt')
          retryKey=key
          await new Promise(resolve=>setTimeout(resolve,30000))
          continue
        }
        if(state.rolledBack){notify(tr('companion.rolledBack'),true);return}
        if(state.pendingRestart){notify(tr('companion.pendingRestart'));return}
        if(state.updated)notify(tr('companion.autoUpdated'))
      }
      return startInstalledCompanion(state,current,blocked)
    }
    if(state.installed!==false||state.declined||sessionStorage.getItem(companionSeen(state.key)))return
    while(current()&&document.hidden)await new Promise(resolve=>setTimeout(resolve,500))
    if(!current())return
    // A settings or update dialog can open while the headset is responding.
    if(blocked())continue
    const box=$('dialog')
    const closed=dialog(tr('companion.offer'),
      '<div id="companionOffer"><p>'+esc(tr('companion.features'))+'</p><p>'+esc(tr('companion.helper'))+
      '</p><p>'+esc(tr('companion.launch'))+'</p><small>'+esc(tr('companion.choices'))+'</small></div>',tr('index.install'))
    sessionStorage.setItem(companionSeen(state.key),'1')
    const later=box.querySelector('[value=no]'),decline=document.createElement('button')
    later.textContent=tr('companion.later')
    later.focus({preventScroll:true})
    decline.className='gray'
    decline.textContent=tr('companion.decline')
    decline.onclick=()=>box.close('decline')
    box.querySelector('.dialogbar').append(decline)
    const install=await closed
    if(!current()||(!install&&box.returnValue!=='decline'))return
    try{
      if(install)notify(tr('companion.installing'))
      const result=await changeCompanion(install?'companionInstall':'companionDecline',state.key)
      if(install&&current())notify(tr(result.running?'companion.running':
        result.headsetAutostart?'companion.startsWithVR':'companion.installedHint'))
    }catch(error){if(current())report(error)}
    return
  }
}
function bindCompanionSettings(markChanges){
  const status=$('companionStatus'),button=$('companionAction'),upgrade=$('companionUpdate')
  const pcOption=$('companionAutoStart').parentElement,headsetHint=$('companionAutostartInfo')
  const remove=$('companionUninstall'),confirm=$('companionConfirm'),cancel=$('companionCancel')
  function confirming(active){
    confirm.hidden=!active
    remove.parentElement.hidden=active
    remove.setAttribute('aria-expanded',String(active))
  }
  cancel.onclick=()=>{
    confirming(false)
    remove.focus({preventScroll:true})
  }
  async function update(op,key,previous){
    const session=companionSession
    const current=()=>session===companionSession&&$('dialog').open&&status.isConnected
    confirming(false)
    button.hidden=upgrade.hidden=headsetHint.hidden=remove.hidden=true
    pcOption.hidden=online
    if(!online){status.textContent=tr('controls.connectYourHeadset');return}
    status.textContent=tr(!op?'app.checking':op==='companionInstall'?'companion.installing':
      op==='companionUninstall'?'companion.uninstalling':op==='companionUpdate'?'companion.updating':'app.launching')
    try{
      if(op)sessionStorage.setItem(companionSeen(key),'1')
      const request=op?changeCompanion(op,key,previous):companionPending??call('companionStatus')
      if(companionPending)markChanges()
      const state=await request
      if(!current())return
      showCompanionLink(state.linkStatus)
      const headsetLaunch=state.installed&&(state.headsetAutostart||state.autostartDisabled)
      pcOption.hidden=!state.installed||!!headsetLaunch
      headsetHint.hidden=!headsetLaunch
      if(!headsetHint.hidden)headsetHint.textContent=tr(state.autostartDisabled?
        'companion.autostartDisabled':'companion.headsetAutostart')
      const canInstall=state.available&&state.installed===false
      const canStart=state.available&&state.installed&&!state.running
      status.textContent=tr(state.running?'companion.running':!state.available?'companion.unavailable':
        op==='companionStart'?'companion.startFailed':op==='companionUpdate'?'companion.updated':
        op==='companionUninstall'?'companion.uninstalled':state.installed?'companion.installed':'companion.missing')
      if(!state.key)return
      if(state.pendingRestart)status.textContent=tr('companion.pendingRestart')
      if(state.available&&state.installed&&state.updateAvailable){
        status.textContent=tr(state.running?'companion.exitToUpdate':'companion.different')
        if(op==='companionStart'&&!state.running)status.textContent+=' '+tr('companion.startFailed')
        upgrade.textContent=tr(state.running?'companion.recheck':'companion.update')
        upgrade.onclick=state.running?()=>update():()=>update('companionUpdate',state.key)
        upgrade.hidden=false
      }
      if(state.available&&state.installed&&state.managed&&state.version){
        remove.hidden=false
        remove.onclick=()=>{
          if(!current())return
          confirming(true)
          cancel.focus()
          $('companionConfirmRemove').onclick=()=>{
            if(current()&&!confirm.hidden)update('companionUninstall',state.key,state.version)
          }
        }
      }
      if(!(canInstall||canStart))return
      button.textContent=tr(canInstall?'index.install':'companion.start')
      button.onclick=()=>update(canInstall?'companionInstall':'companionStart',state.key)
    }catch(error){
      if(!current()){if(op)report(error);return}
      status.textContent=error.message
      button.textContent=tr(op==='companionUpdate'||op==='companionUninstall'?'companion.recheck':'steam.retry')
      button.onclick=()=>update()
    }finally{if(current())markChanges()}
    button.hidden=false
  }
  return update
}

async function commanderSettings(){
  const lang=document.documentElement.lang
  const done=dialog(tr('settings.title'),
    '<div class="sectionTabs" role="tablist" aria-label="'+esc(tr('settings.title'))+'">'+
    '<button type="button" role="tab" id="generalTab" aria-controls="generalSettings" aria-selected="true">'+esc(tr('settings.general'))+'</button>'+
    '<button type="button" role="tab" id="sidebarTab" aria-controls="sidebarEditor" aria-selected="false" tabindex="-1">'+esc(tr('settings.sidebar'))+'</button></div>'+
    '<div id="generalSettings" class="commanderSettings" role="tabpanel" aria-labelledby="generalTab">'+
    '<label for="commanderLanguage">'+esc(tr('settings.language'))+'</label>'+
    '<select id="commanderLanguage"><option value="ru" lang="ru">Русский</option><option value="en" lang="en">English</option></select>'+
    '<p>'+esc(tr('settings.hint'))+'</p>'+
    '<label class="check monitorOption"><input type="checkbox" id="lightMonitoring" aria-describedby="monitorHint">'+
    esc(tr('settings.lightMonitoring'))+'</label><p id="monitorHint">'+esc(tr('settings.lightMonitoringHint'))+'</p>'+
    '<div class="companionSetting"><div><b>Frame Commander Companion</b><p id="companionStatus" role="status"></p></div>'+
    '<div class="companionActions"><button type="button" class="gray" id="companionAction" aria-describedby="companionStatus" hidden></button>'+
    '<button type="button" class="blue" id="companionUpdate" aria-describedby="companionStatus" hidden></button>'+
    '<button type="button" class="gray" id="companionUninstall" aria-expanded="false" aria-controls="companionConfirm" hidden>'+esc(tr('companion.uninstall'))+'</button></div></div>'+
    '<div id="companionConfirm" role="group" aria-labelledby="companionConfirmTitle" hidden>'+
    '<b id="companionConfirmTitle">'+esc(tr('companion.uninstallTitle'))+'</b><p id="companionKeep">'+esc(tr('companion.uninstallHint'))+'</p>'+
    '<div class="companionActions"><button type="button" class="gray" id="companionCancel">'+esc(tr('index.cancelDialog'))+'</button>'+
    '<button type="button" class="danger" id="companionConfirmRemove" aria-describedby="companionKeep">'+esc(tr('companion.uninstall'))+'</button></div></div>'+
    '<p class="monitorOption" id="companionAutostartInfo" hidden></p>'+
    '<label class="check monitorOption"><input type="checkbox" id="companionAutoStart">'+
    esc(tr('companion.autoStart'))+'</label>'+
    (linuxDesktop?'<p class="monitorOption">'+esc(tr('companion.helper'))+'</p>':
      '<label class="check monitorOption"><input type="checkbox" id="companionSharing" aria-describedby="companionSharingHint">'+
      esc(tr('companion.sharing'))+'</label><p class="monitorOption" id="companionSharingHint">'+esc(tr('companion.sharingHint'))+
      '</p><p class="monitorOption" id="companionLinkStatus" role="status" hidden></p>')+'</div>'+
    '<div id="sidebarEditor" role="tabpanel" aria-labelledby="sidebarTab" hidden>'+
    '<div class="shortcutTitle"><p>'+esc(tr('settings.sidebarHint'))+'</p>'+
    '<button id="resetMenu" class="text-btn">'+icon('refresh')+esc(tr('settings.defaultMenu'))+'</button></div>'+
    '<div class="shortcutColumns">'+
    '<div><div class="shortcutHeading" id="activeHeading">'+esc(tr('app.quickAccess'))+'<span id="linkCount"></span></div>'+
    '<div class="shortcutList" id="activeLinks" tabindex="0" role="group" aria-labelledby="activeHeading"></div></div>'+
    '<div><div class="shortcutHeading"><label id="availableHeading" for="findLink">'+esc(tr('settings.available'))+'</label>'+
    '<div class="search">'+icon('search')+'<input id="findLink" type="search" autocomplete="off" placeholder="'+esc(tr('settings.searchSections'))+'"></div></div>'+
    '<div class="shortcutList" id="availableLinks" tabindex="0" role="group" aria-labelledby="availableHeading"></div></div>'+
    '</div></div>',tr('controls.apply'))

  // Keep the draft, search and list positions intact when switching panels.
  const settingsTabs=[$('generalTab'),$('sidebarTab')]
  function showTab(activeTab){
    for(const tab of settingsTabs){
      const selected=tab===activeTab
      tab.setAttribute('aria-selected',String(selected))
      tab.tabIndex=selected?0:-1
      $(tab.getAttribute('aria-controls')).hidden=!selected
    }
    activeTab.focus({preventScroll:true})
  }
  for(const tab of settingsTabs){
    tab.onclick=()=>showTab(tab)
    tab.onkeydown=e=>{
      if(!['ArrowLeft','ArrowRight','Home','End'].includes(e.key))return
      e.preventDefault()
      if(e.key==='Home')showTab(settingsTabs[0])
      else if(e.key==='End')showTab(settingsTabs[1])
      else showTab(settingsTabs.find(other=>other!==tab))
    }
  }
  const select=$('commanderLanguage'),apply=$('dialog').querySelector('[value=yes]')
  select.value=lang
  const light=$('lightMonitoring')
  light.checked=lightMonitoring
  const autoStart=$('companionAutoStart')
  autoStart.checked=companionAutoStart
  const sharing=$('companionSharing')
  if(sharing)sharing.checked=companionSharing
  showCompanionLink(companionLink)
  const editor=$('sidebarEditor'),left=$('activeLinks'),right=$('availableLinks'),search=$('findLink')
  let draft=[...shortcutIds],languageTouched=false
  const sameAs=ids=>draft.length===ids.length&&draft.every((id,i)=>id===ids[i])
  function markChanges(){
    apply.disabled=!!companionPending||languageSelected&&select.value===lang&&light.checked===lightMonitoring&&autoStart.checked===companionAutoStart&&(!sharing||sharing.checked===companionSharing)&&sameAs(shortcutIds)
    $('resetMenu').disabled=sameAs(defaultShortcuts)
  }
  select.onchange=()=>{languageTouched=true;markChanges()}
  light.onchange=autoStart.onchange=markChanges
  if(sharing)sharing.onchange=markChanges
  function row(id,i){
    const [img,name]=quickLinks.get(id),active=i!=null
    const action=(key,symbol,disabled=false)=>{
      const hint=esc(tr('settings.'+key))
      return '<button data-edit="'+key+'" title="'+hint+'" aria-label="'+hint+' · '+esc(name)+'"'+(disabled?' disabled':'')+'>'+icon(symbol)+'</button>'
    }
    return '<div class="shortcutRow" draggable="true" data-link="'+id+'">'+
      '<i class="grip" aria-hidden="true"></i>'+icon(img)+'<span title="'+esc(name)+'">'+esc(name)+'</span>'+
      (active?action('up','up',i===0)+action('down','up',i===draft.length-1)+action('removeLink','close'):action('addLink','plus'))+'</div>'
  }
  const emptyList=key=>'<div class="noLinks">'+esc(tr('settings.'+key))+'</div>'
  function available(){
    const filter=search.value.trim().toLowerCase()
    right.innerHTML=shortcutGroups.map(([title,items])=>{
      const rows=items.filter(([id,,name])=>!draft.includes(id)&&(title+' '+name).toLowerCase().includes(filter))
      return rows.length?'<div class="shortcutGroup">'+esc(title)+'</div>'+rows.map(([id])=>row(id)).join(''):''
    }).join('')||emptyList(draft.length===quickLinks.size?'allAdded':'noMatches')
  }
  function render(){
    $('linkCount').textContent=draft.length
    left.innerHTML=draft.map(row).join('')||emptyList('emptyMenu')
    available()
    markChanges()
  }
  // Shortcut changes stay in this dialog until Apply. Null removes an item.
  function move(id,index,focus){
    draft=draft.filter(item=>item!==id)
    if(index!=null)draft.splice(index,0,id)
    render()
    const item=left.querySelector('[data-link="'+id+'"]')
    item?.scrollIntoView({block:'nearest'})
    if(focus){
      const target=item||left.children[Math.min(focus.old,left.children.length-1)]
      const action=target?.querySelector('[data-edit="'+focus.key+'"]:enabled')||target?.querySelector('button:enabled')
      const next=action||search
      next.focus({preventScroll:true})
    }
  }
  $('resetMenu').onclick=()=>{
    draft=[...defaultShortcuts]
    search.value=''
    render()
    left.scrollTop=right.scrollTop=0
  }
  search.oninput=()=>{available();right.scrollTop=0}
  editor.onclick=e=>{
    const button=e.target.closest('[data-edit]')
    if(!button||button.disabled)return
    const id=button.closest('[data-link]').dataset.link,old=draft.indexOf(id),key=button.dataset.edit
    const index={addLink:draft.length,removeLink:null,up:old-1,down:old+1}[key]
    move(id,index,e.detail===0?{old,key}:null)
  }
  bindShortcutDrag(editor,left,right,move)
  render()
  refreshCompanionSettings=bindCompanionSettings(markChanges)
  refreshCompanionSettings()
  const accepted=await done
  refreshCompanionSettings=null
  if(!accepted)return
  if(busy||running||connecting||inspecting||powerRun?.running||opening)throw new Error(tr('settings.busy'))
  const changes={}
  if(!sameAs(shortcutIds))changes.shortcuts=draft
  if(light.checked!==lightMonitoring)changes.lightMonitoring=light.checked
  if(sharing&&sharing.checked!==companionSharing)changes.companionSharing=sharing.checked
  if(autoStart.checked!==companionAutoStart)changes.companionAutoStart=autoStart.checked
  if(select.value!==lang||languageTouched||!Object.keys(changes).length)changes.language=select.value
  if(select.value!==lang && !await sshTerminal.confirmClose())return
  await call('commanderSettings',changes)
  lightMonitoring=light.checked
  companionAutoStart=autoStart.checked
  if(sharing)companionSharing=sharing.checked
  if(changes.language)languageSelected=true
  if(changes.shortcuts){shortcutIds=draft;sidebar()}
  if(select.value===lang)return
  // Store only the section identifier. Credentials and form values never enter session storage.
  sessionStorage.setItem('commanderSection',history[position]||'home')
  location.reload()
}

function bindShortcutDrag(editor,left,right,move){
  let source=null
  function clearMarker(){
    editor.querySelector('.insertBefore,.insertAfter')?.classList.remove('insertBefore','insertAfter')
    left.classList.remove('dropHere')
    right.classList.remove('dropHere')
  }
  function finish(){
    clearMarker()
    source?.classList.remove('dragging')
    source=null
  }
  editor.ondragstart=e=>{
    source=e.target.closest('[data-link]')
    if(!source)return
    e.dataTransfer.effectAllowed='move'
    e.dataTransfer.setData('application/x-commander-shortcut','move')
    source.classList.add('dragging')
  }
  function position(e){
    clearMarker()
    if(!source)return
    const list=e.target.closest('.shortcutList')
    if(!list||list===right&&right.contains(source))return
    e.preventDefault()
    e.dataTransfer.dropEffect='move'
    list.classList.add('dropHere')
    if(list===right)return null
    const rows=[...left.querySelectorAll('[data-link]')].filter(row=>row!==source)
    const index=rows.findIndex(row=>{
      const rect=row.getBoundingClientRect()
      return e.clientY<rect.top+rect.height/2
    })
    if(index<0)rows.at(-1)?.classList.add('insertAfter')
    else rows[index].classList.add('insertBefore')
    return index<0?rows.length:index
  }
  editor.ondragover=position
  editor.ondragleave=e=>{if(!e.relatedTarget||!editor.contains(e.relatedTarget))clearMarker()}
  editor.ondragend=finish
  editor.ondrop=e=>{
    const index=position(e),id=source?.dataset.link
    finish()
    if(index!==undefined)move(id,index)
  }
}
