'use strict'
const toolGroups = [
  {view:tr('app.streaming'),share:tr('controls.obsAndDiscord'),desktopVR:tr('controls.pcScreenAndMiracast'),movies:tr('controls.vr180360Video')},
  {shots:tr('tools.screenshotsAndVideos'),autoSync:tr('controls.autoCopy'),pad:tr('controls.keyboardAndTouchpad')},
  androidTools,
  {transfer:tr('controls.fileTransfer'),storage:tr('index.storage'),backup:tr('controls.backups')},
  {powerReport:tr('controls.powerMeasurements'),wireless:tr('controls.wirelessAdapter')}
]
function toolSection(id){
  if(id==='metaLibrary'||id==='community')return id
  return Object.hasOwn(steamTools,id)?'games':Object.hasOwn(androidTools,id)?'appStore':'control'
}
function sectionButtons(items,current){
  return Object.entries(items).map(([key,title])=>{
    const attr=key==='games'||key==='games:running'?'page':'tool'
    return '<button data-'+attr+'="'+key+'"'+(key===current?' class="selected" aria-current="page"':'')+'>'+esc(title)+'</button>'
  }).join('')
}
function gameTabs(current){
  return sectionButtons({games:tr('app.installedTab'),'games:running':tr('app.runningTab'),...steamTools},current)
}
let directoryPosition=0,toolPage='',opening=false,leaveWorkspace=null
function suspendTool(){
  leaveWorkspace?.()
  leaveWorkspace=null
  opening=false
}
function disposeTools(){
  suspendTool()
  powerRun=null
  frameFilters={}
  resetVideoIndicator()
  $('work').replaceChildren()
  toolPage=''
  installedFilter='all'
  installedQuery=''
  history=history.slice(0,position+1).filter(route=>!route.startsWith('tool:'))
  position=history.length-1
}
function openTool(id){if(toolPages.has(id)||quickLinks.has('tool:'+id))go('tool:'+id)}
const toolRequest=(action,params={})=>call('toolAction',{action,...params})
async function toolJob(operation,params,message){
  if(busy)return false
  busy=true;sync()
  transferStatus(operation==='record'?tr('tools.recordingScreen'):
    operation==='communityRepairSteam'?tr('community.videoAdding'):
    operation==='communityUninstall'?tr('tools.removingModule'):tr('tools.downloadingApp'))
  $('cancel').hidden=operation==='communityUninstall'||operation==='communityRepairSteam'
  try{
    const path=await call(operation,params)
    notify(message+'\n'+path,false,operation==='record'?{path}:null)
    return true
  }catch(e){
    if(e.canceled&&operation.startsWith('community'))notify(e.message)
    else report(e)
    return false
  }
  finally{
    busy=false;sync()
    transferStatus(null)
    $('cancel').hidden=true
  }
}
async function renderTool(id){
  if(!toolPages.has(id)){showControls('tools');return}
  suspendTool()
  toolPage=id
  const section=toolSection(id)
  if(section==='control')mode='tools'
  const group=toolGroups.find(items=>Object.hasOwn(items,id))
  $('toolName').textContent=section==='games'?tr('index.gamesOnHeadset'):section==='appStore'?'F-Droid':toolPages.get(id)
  $('toolDirectory').hidden=section!=='control'||id==='view'
  $('toolTabs').innerHTML=section==='games'?gameTabs(id):sectionButtons(group||{},id)
  $('toolTabs').hidden=!$('toolTabs').childElementCount
  $('toolInstall').hidden=section==='metaLibrary'||section==='community'||section==='control'&&id!=='linuxApps'
  $('toolInstall').onclick=()=>go('installer')
  const box=$('work'),status=$('toolStatus'),scope=new AbortController()
  box.replaceChildren()
  $('toolStage').scrollTop=0
  status.hidden=false
  const needsHeadset=id==='community'?moduleFilter.mode==='installed':!['appStore','metaLibrary','steamStore','wireless'].includes(id)
  if(!online&&needsHeadset){
    status.innerHTML=empty(tr('tools.connectYourHeadsetToOpenThis'),true,'vr')
    return
  }
  status.textContent=id==='metaLibrary'?tr('tools.loadingMetaLibrary'):tr('tools.loading')
  opening=true
  const ctx={
    live:()=>!scope.signal.aborted,
    listen:(el,ev,fn)=>el.addEventListener(ev,fn,{signal:scope.signal}),
    onExit:fn=>scope.signal.addEventListener('abort',fn,{once:true}),
    html:s=>{if(!scope.signal.aborted){box.innerHTML=s;status.hidden=true}}
  }
  leaveWorkspace=()=>scope.abort()
  const handlers={
    community:communityPage,
    share:broadcastPage,desktopVR:panoramaPage,movies:panoramaPage,
    appStore:androidStore,androidLibrary:c=>installedApps(c,true),androidSettings:androidDisplay,metaLibrary:metaLibraryPage,
    sideloaded:c=>installedApps(c,false),getgames:steamGames,steamStore:steamGames,
    shots:mediaPage,autoSync:syncPage,view:surfacePage,pad:surfacePage,backup:backups,
    storage:storagePage,linuxApps:flatpakPage,powerReport:powerReport,wireless:wirelessPage,
    transfer:c=>c.html(`<section class="panel"><h2>${tr('controls.transferFiles')}</h2><p>${tr('tools.dropFilesHereOrOpenFolders')}</p>
    <div class="toolLine"><button class="blue" data-page="files">${tr('tools.openFileManager')}</button><button class="gray" data-page="installer">${tr('tools.addGame')}</button></div></section>`)
  }
  try{
    await handlers[id](ctx)
  }catch(e){
    ctx.html(`<section class="panel"><p>${esc(e.message)}</p><button class="gray" data-tool="${id}">${tr('steam.retry')}</button></section>`)
  }finally{if(ctx.live())opening=false}
}
function surfacePage(ctx){
  const view=toolPage==='view'
  ctx.html('<section id="surfacePanel" class="panel"></section>')
  ctx.onExit(mountSurface($('surfacePanel'),data=>call('toolAction',data),view,!view))
}
function diskSize(d){
  return `<p>${tr('tools.free')} ${size(d.free)} ${tr('app.of')} ${size(d.total)} ${tr('tools.used')} ${size(d.used)}</p><progress max="${d.total}" value="${d.used}"></progress>`
}
async function storagePage(ctx){
  const mounts=await toolRequest('storage')
  ctx.html(`<div class="toolLine"><p class="fill">${tr('tools.librariesOnTheSameDriveShare')}</p>
    <button class="gray" data-tool="storage">${tr('index.refresh')}</button></div><div id="storageResult"><section id="storageUfs" class="panel ufsHealth" hidden></section>${mounts.map((d,i)=>`<section class="panel">
    <div class="toolLine"><h2 class="fill">${i?esc(d.path):tr('tools.userDataPartition')}</h2><button class="gray" data-directory="${esc(d.path)}">${tr('index.files')}</button></div>
    ${diskSize(d)}${d.apps.sort((a,b)=>b.size-a.size).map(g=>`<div class="toolItem"><b class="fill">${esc(g.name)}</b><span>${size(g.size)}</span></div>`).join('')}</section>`).join('')}</div>`)
  if(ctx.live())paintStorageHealth()
}
async function mediaPage(ctx){
  const media=await toolRequest('media')
  if(!ctx.live())return
  const group=kind=>media.filter(m=>m.kind===kind)
  const date=m=>new Date(m.time*1000).toLocaleString(uiLocale,{dateStyle:'short',timeStyle:'short'})
  const saved=m=>m.local?tr('app.openOnPc'):m.kind==='shot'?tr('catalog.save'):tr('tools.exportMp4')
  const removeTitle=tr('tools.removeFromHeadset')
  const items=kind=>`<div class="mediaGrid">`+group(kind).map(m=>`<article class="mediaCard">
    <button class="mediaPhoto" data-preview="${m.id}" aria-label="${tr('tools.openPreview')} ${esc(m.name)}" title="${tr('tools.enlarge')}">
      <span>${m.kind==='shot'?tr('tools.loading'):tr('tools.firstFrame')}</span><img hidden alt="${esc(m.name)}">
      ${m.kind==='video'?`<em>${tr('tools.video')}</em>`:''}
    </button>
    <div class="mediaInfo"><b title="${esc(m.name)}">${esc(m.name)}</b>
    <small>${date(m)} · ${size(m.size)}</small>
    <div class="mediaActions"><button class="${m.local?'gray':'blue'}" data-save="${m.id}">${saved(m)}</button>
    <button class="gray mediaDelete" data-delete-media="${m.id}" title="${removeTitle}" aria-label="${removeTitle} · ${esc(m.name)}">${icon('trash')}</button></div></div>
    </article>`).join('')+'</div>'
  const shots=group('shot'),videos=group('video')
  ctx.html(`<section class="panel"><div class="toolLine"><h2 class="fill">${tr('tools.screenshots')} <small>${shots.length}</small></h2>
    <button class="gray" data-tool="shots">${tr('index.refresh')}</button>
    <button id="allShots" class="blue" ${shots.length?'':'disabled'}>${tr('tools.saveAllScreenshots')}</button></div>
    ${shots.length?items('shot'):`<p>${tr('tools.noScreenshotsOnTheHeadsetYet')}</p>`}</section>
    <section class="panel"><h2>${tr('tools.recordings')} <small>${videos.length}</small></h2>
    ${videos.length?items('video'):`<p>${tr('tools.noRecordingsOnTheHeadsetYet')}</p>`}</section>
    <section class="panel"><h2>${tr('tools.recordWithAudio')}</h2><div class="toolLine"><select id="recordSource"><option value="eye">${tr('tools.steamvrMirror')}</option>
    <option value="desktop">${tr('community.desktop')}</option><option value="app">${tr('tools.appWindow')}</option></select>
    <label>${tr('tools.durationS')} <input type="number" id="durationSec" min="1" max="10800" value="60"></label>
    <button class="blue" id="recordNow">${tr('tools.startRecording')}</button></div>
    <p>${tr('tools.screenshotsGoToPicturesAndRecordings')}</p></section>`)
  $('recordNow').onclick=()=>toolJob('record',{source:$('recordSource').value,seconds:Math.round(+$('durationSec').value)},tr('tools.recordingSaved'))
  const cards=all('#work [data-preview]'),buttons=all('#work [data-save]'),deletes=all('#work [data-delete-media]')
  const batch=$('allShots')
  let pending=false
  function lockMedia(value){
    pending=value
    for(const button of [...buttons,...deletes])button.disabled=value
    batch.disabled=value||!shots.length
  }
  const queue=new Set()
  let loading=0
  async function loadNext(){
    if(!ctx.live()||loading>=2||!queue.size)return
    const button=queue.values().next().value
    queue.delete(button);observer.unobserve(button)
    loading++
    try{
      const data=await toolRequest('preview',{id:button.dataset.preview,small:true})
      if(!ctx.live())return
      const img=button.querySelector('img')
      img.src=data
      await img.decode()
      button.querySelector('span').hidden=true
      img.hidden=false
    }catch{button.querySelector('span').textContent=tr('tools.previewUnavailable')}
    finally{loading--;loadNext()}
  }
  const observer=new IntersectionObserver(entries=>{
    for(const entry of entries)entry.isIntersecting?queue.add(entry.target):queue.delete(entry.target)
    loadNext();loadNext()
  },{root:$('toolStage'),rootMargin:'180px'})
  cards.forEach(b=>observer.observe(b))
  ctx.onExit(()=>{observer.disconnect();queue.clear()})
  async function save(ids){
    if(pending)return
    lockMedia(true)
    try{
      const result=await toolRequest('saveMedia',{ids})
      if(!ctx.live())return
      if(result.failures.length)await dialog(tr('tools.copyErrors'),esc(result.failures.join('\n')))
      else if(result.results.length)notify(`${tr('tools.filesSaved')} `+result.results.length+'\n'+result.results[0],false,
        {path:result.results[0],folder:result.results.length>1})
      else notify(tr('tools.filesAlreadySaved'))
      if(!ctx.live())return
      const current=new Map((await toolRequest('media')).map(m=>[m.id,m.local]))
      buttons.forEach(b=>{
        if(!b.isConnected)return
        const m=media.find(m=>m.id===b.dataset.save)
        m.local=current.get(m.id)
        b.textContent=saved(m);b.className=m.local?'gray':'blue'
      })
    }catch(e){report(e)}
    finally{lockMedia(false)}
  }
  async function removeMedia(m){
    if(pending||busy||!online||!ctx.live())return
    const shot=m.kind==='shot', list=shot?shots:videos
    if(!list.includes(m))return
    const confirmed=await dialog(tr(shot?'tools.deleteScreenshot':'tools.deleteRecording'),
      '<b>'+esc(m.name)+'</b>\n'+date(m)+(m.segmented?'':' · '+size(m.size))+'\n\n'+
      tr(m.segmented?'tools.deleteClipNote':'tools.deleteMediaNote'),tr('app.delete'),false,true)
    if(!confirmed||pending||busy||!online||!ctx.live())return false
    lockMedia(true)
    try{
      await toolRequest('deleteMedia',{id:m.id,confirmed:true})
      notify(tr('tools.mediaRemoved')+' · '+m.name)
      if(!ctx.live())return true
      const photo=cards.find(b=>b.dataset.preview===m.id)
      const grid=photo.closest('.mediaGrid')
      observer.unobserve(photo)
      queue.delete(photo)
      photo.closest('.mediaCard').remove()
      list.splice(list.indexOf(m),1)
      grid.closest('.panel').querySelector('h2 small').textContent=list.length
      if(!list.length){
        const empty=document.createElement('p')
        empty.textContent=tr(shot?'tools.noScreenshotsOnTheHeadsetYet':'tools.noRecordingsOnTheHeadsetYet')
        grid.replaceWith(empty)
      }
      return true
    }catch(e){report(e)}
    finally{lockMedia(false)}
  }
  deletes.forEach(b=>b.onclick=()=>removeMedia(media.find(m=>m.id===b.dataset.deleteMedia)))
  batch.onclick=()=>save(shots.map(m=>m.id))
  buttons.forEach(b=>b.onclick=()=>{
    const m=media.find(m=>m.id===b.dataset.save)
    if(m.local)openMedia(m.local)
    else save([m.id])
  })
  cards.forEach(b=>b.onclick=async()=>{
    const row=media.find(m=>m.id===b.dataset.preview)
    const list=row.kind==='shot'?shots:videos
    let pos=list.indexOf(row),seq=0,remove=false
    const done=dialog(row.kind==='shot'?tr('tools.screenshot'):tr('tools.videoFrame'),
      `<div class="galleryPreview"><img hidden alt=""><span></span></div><div class="galleryNav"><button class="gray" id="galleryPrev" aria-label="${tr('tools.previous')}">←</button><span id="galleryName"></span><button class="gray" id="galleryNext" aria-label="${tr('tools.next')}">→</button>
       <button class="gray mediaDelete" id="galleryRemove" title="${removeTitle}" aria-label="${removeTitle}">${icon('trash')}</button></div>`)
    const img=document.querySelector('.galleryPreview img'),status=img.nextElementSibling
    async function show(step){
      const index=++seq
      pos=(pos+step+list.length)%list.length
      const current=list[pos]
      $('galleryName').textContent=(pos+1)+' / '+list.length+'   ·   '+current.name+'   ·   '+date(current)
      img.hidden=true;status.hidden=false;status.textContent=tr('tools.loading')
      try{
        const data=await toolRequest('preview',{id:current.id})
        if(index!==seq)return
        img.src=data;img.alt=current.name;img.hidden=false;status.hidden=true
      }catch(e){if(index===seq)status.textContent=e.message}
    }
    $('galleryPrev').disabled=$('galleryNext').disabled=list.length<2
    $('galleryPrev').onclick=()=>show(-1)
    $('galleryNext').onclick=()=>show(1)
    $('galleryRemove').disabled=pending||busy
    $('galleryRemove').onclick=()=>{remove=true;$('dialog').close('no')}
    const arrows=e=>{
      if(!e.altKey&&list.length>1&&['ArrowLeft','ArrowRight'].includes(e.key)){e.preventDefault();show(e.key==='ArrowRight'?1:-1)}
    }
    $('dialog').addEventListener('keydown',arrows)
    show(0)
    await done
    seq++;$('dialog').removeEventListener('keydown',arrows);img.removeAttribute('src')
    if(remove&&ctx.live()){
      const deleted=await removeMedia(list[pos])
      const next=list[Math.min(pos,list.length-1)]
      if(ctx.live()&&next&&deleted!==undefined)cards.find(btn=>btn.dataset.preview===next.id)?.click()
    }
  })
}
async function syncPage(ctx){
  const data=await toolRequest('sync')
  if(!ctx.live())return
  const option=(id,title,folder,on)=>`<label class="syncOption"><input id="${id}" type="checkbox" ${on?'checked':''}>
    <span><b>${title}</b><small>${esc(folder)}</small></span></label>`
  ctx.html(`<section class="panel" id="syncSettings"><h2>${tr('tools.whatToCopyToThisPc')}</h2>
    <p>${tr('tools.whileConnectedTheAppChecksFor')}</p>
    ${option('syncShots',tr('tools.screenshots'),data.pictures,data.shots)}
    ${option('syncVideo',tr('tools.recordingsAndMp4Clips'),data.movies,data.videos)}
    <div class="toolLine"><button id="setSync" class="blue">${tr('catalog.save')}</button><button class="gray" data-tool="shots">${tr('tools.screenshotsAndVideos')}</button></div></section>`)
  $('setSync').onclick=()=>toolRequest('sync',{shots:$('syncShots').checked,videos:$('syncVideo').checked}).then(()=>notify(tr('tools.copySettingsSaved'))).catch(report)
}
async function backups(ctx){
  const list=await toolRequest('backups')
  if(!ctx.live())return
  ctx.html(`<section class="panel"><h2>${tr('tools.gameSavesAndSettings')}</h2><p>${tr('tools.closeGamesBeforeCopyingTheApp')}</p>
    <p class="toolWarning">${tr('tools.backupsInDocumentsAreUnencryptedAnd')}</p>
    <div class="toolLine" id="backupKinds"><label><input type="checkbox" id="backupSaves" checked> ${tr('tools.steamSaves')}</label>
    <label><input type="checkbox" id="backupSettings" checked> ${tr('tools.settingsAndShortcuts')}</label>
    <label><input type="checkbox" id="backupProton"> ${tr('tools.protonGames')}</label>
    <label><input type="checkbox" id="backupLinux"> ${tr('app.linuxGames')}</label>
    <label><input type="checkbox" id="backupAndroid"> ${tr('catalog.androidData')}</label></div>
    <div id="backupGames" hidden></div>
    <p>${tr('tools.theSameSelectionAppliesToRestore')}</p>
    <div class="toolLine"><button class="gray" id="estimateBackup">${tr('tools.estimateSize')}</button><button class="blue" id="makeBackup">${tr('tools.createBackup')}</button><button class="gray" data-power="game">${tr('controls.returnToGamingMode')}</button></div>
    <p id="backupNote" role="status"></p></section>
    <section class="panel"><h2>${tr('tools.backupsOnThisPc')}</h2>${list.map((id,i)=>`<div class="toolItem"><b class="fill">${esc(id)}</b><button class="gray" data-verify="${i}">${tr('tools.verify')}</button>
    <button class="gray" data-restore="${i}">${tr('tools.restore')}</button></div>`).join('')||`<p>${tr('tools.noBackupsYet')}</p>`}</section>`)
  const extra=()=>$('backupProton').checked||$('backupLinux').checked
  const byType=g=>g.key.startsWith('proton:')?$('backupProton').checked:$('backupLinux').checked
  const choices=games=>games.map(g=>`<label class="saveGame"><input type="checkbox" checked value="${esc(g.key)}">
      <span>${esc(g.title)}<small>${g.key.startsWith('proton:')?'Proton · '+esc(g.key.slice(7)):'Linux'} ${tr('tools.files')} ${g.count}</small></span><b>${size(g.bytes)}</b></label>`).join('')
  let gameList,scanning=false
  async function chooseSaves(){
    const box=$('backupGames')
    box.hidden=!extra()
    if(!extra()||scanning)return
    scanning=true
    box.textContent=tr('tools.lookingForSaves')
    try{
      gameList??=await toolRequest('backupGames')
      if(ctx.live())box.innerHTML=choices(gameList.filter(byType))||tr('tools.noSavesOfTheSelectedType')
    }catch(e){if(ctx.live())box.textContent=e.message}
    finally{scanning=false}
  }
  async function perform(action,id){
    if(busy)return
    const kinds=all('#backupKinds input:checked').map(i=>i.parentElement.textContent.trim())
    if(!kinds.length&&action!=='verifyBackup')return notify(tr('tools.selectDataToBackUpOr'))
    if(scanning&&action!=='verifyBackup')return notify(tr('tools.waitForTheSaveSearchTo'))
    let games=all('#backupGames input:checked').map(i=>i.value)
    if(action==='restoreBackup'){
      const archive=extra()?await toolRequest('backupContents',{id}).catch(report):[]
      if(!archive||!ctx.live())return
      const select=extra()?'<div id="archiveGames">'+(choices(archive.filter(byType))||tr('tools.noSavesOfThisTypeIn'))+'</div>':''
      if(!await dialog(tr('tools.restoreSelectedBackup'),esc(id)+'\n\n'+esc(kinds.join(', '))+select+
        `\n\n${tr('tools.selectedDataWillBeReplacedAfter')}`,tr('tools.restore'),false,true))return
      games=all('#archiveGames input:checked').map(i=>i.value)
    }
    const options={id,games,proton:$('backupProton').checked,linux:$('backupLinux').checked,android:$('backupAndroid').checked,saves:$('backupSaves').checked,settings:$('backupSettings').checked}
    const fields=all('#work button,#work input')
    fields.forEach(b=>b.disabled=true)
    busy=true;sync()
    $('backupNote').textContent=tr('tools.processingFiles')
    try{
      const result=await toolRequest(action,options)
      const message=`${tr('tools.fileCount')} `+result.count+' · '+size(result.bytes)+'\n'+result.path
      if(ctx.live())$('backupNote').textContent=message
      if(action!=='estimateBackup'||!ctx.live())notify(`${tr('tools.done')} `+message)
      if(ctx.live()&&action==='createBackup')renderTool('backup')
    }catch(e){if(ctx.live())$('backupNote').textContent=e.message;report(e)}
    finally{fields.forEach(b=>b.disabled=false);busy=false;sync()}
  }
  $('backupKinds').onchange=e=>{$('backupNote').textContent='';if(['backupProton','backupLinux'].includes(e.target.id))chooseSaves()}
  $('estimateBackup').onclick=()=>perform('estimateBackup')
  $('makeBackup').onclick=()=>perform('createBackup')
  all('[data-verify]').forEach(b=>b.onclick=()=>perform('verifyBackup',list[b.dataset.verify]))
  all('[data-restore]').forEach(b=>b.onclick=()=>perform('restoreBackup',list[b.dataset.restore]))
}
async function switchRoute(action,id,live){
  checkSwitch()
  const p=getDevice()
  const needsSecret=!!p.keyPath||!p.canUsePassword
  const msg=(online?linkWarning+` ${tr('tools.ifTheNewConnectionFailsVerification')}`:tr('tools.theHeadsetKeyWillBeVerified'))+
    (needsSecret?`<label>${p.keyPath?tr('tools.keyPassphraseIfRequired'):tr('tools.sshPassword')}<input id="linkSecret" type="password" autocomplete="off"></label>`:'')
  const title=action==='usb'?tr('usb.switch'):action==='direct'?tr('tools.switchToValveAdapter'):tr('tools.switchToWiFi')
  const ok=await dialog(title,msg,tr('tools.switch'),false,online)
  const field=$('linkSecret'),secret=field?.value||''
  if(field)field.value=''
  if(!ok||!live()||p.endpoint!==getDevice().endpoint)return
  checkSwitch()
  busy=true;connecting=true;sync()
  try{
    const res=await call('valve',{action,id,endpoint:p.endpoint,secret})
    profiles=res.profiles;selectedProfile=0;home=res.home;online=true;layout=res.layout
    routeChoice=null
    sshTerminal.reset()
    monitorError=''
    homeLauncher.reset()
    panes.remote=newPane()
    paintPhone({active:false});controllerSeq++;settingsSeq++;settingsModel=null
    resetVideoIndicator()
    const profile=getDevice()
    for(const k of ['host','port','user','keyPath'])$(k).value=profile[k]
    auth()
    if(active==='home'){updateControllers();homeLauncher.enter()}
    notify(`${tr('tools.connected')} `+(profile.addressHint||profile.host))
    companionConnectionChanged()
  }finally{busy=false;connecting=false;sync()}
}
function adapterStatus(a,showAddress=false){
  if(!a)return tr('tools.notConnected')
  if(a.problem===28)return tr('app.driverMissing')
  if(!a.enabled)return tr('app.disabledInWindows')
  if(a.problem)return tr('tools.deviceError')+' '+a.problem
  if(a.peer)return showAddress?a.peer:tr('tools.directNetworkConnected')
  return a.online?tr('tools.waitingForAddress'):tr('app.waitingForPairing')
}
async function wirelessPage(ctx){
  const radioCodes=new Map()
  let selected='',refreshing=false,pending=false,timer,state
  const get=(action,params={})=>call('valve',{action,id:selected,...params})
  const freq=r=>r?.frequency?[(r.frequency>=5925?'6':r.frequency>=4900?'5':'2,4')+` ${tr('tools.ghz')}`,r.frequency+` ${tr('app.mhz')}`,
    r.channel?`${tr('app.channel')} `+r.channel:'',r.width?`${tr('tools.width')} `+r.width+` ${tr('app.mhz')}`:''].filter(Boolean).join(' · '):tr('tools.frequencyUnavailable')
  const value=(k,v)=>`<div><span>${k}</span><b>${esc(v)}</b></div>`
  function draw(){
    const a=state.adapters.find(row=>row.id===selected)||state.adapters[0]
    selected=a?.id||''
    const direct=a?.peer&&a.peer===state.connected
    const ap=state.radios.find(row=>row.ip===a?.peer)
    const wifi=state.radios.find(row=>!row.ap&&row.ip!==a?.peer)
    const region=radioCodes.get(selected)
    const code=region?.code??region
    const regionLocked=linuxDesktop&&state.connected&&!getDevice().viaUsb
    const missingDriver=a?.problem===28
    const status=direct?tr('tools.sshAndSftpViaValve'):adapterStatus(a)
    const button=(act,text,disabled=false,cls='gray')=>`<button class="${cls}" data-adapter="${act}" ${disabled?'disabled':''}>${text}</button>`
    const picker=state.adapters.length>1?`<select id="adapterSelect">${state.adapters.map(n=>`<option value="${esc(n.id)}" ${n.id===selected?'selected':''}>${esc(n.name)}</option>`).join('')}</select>`:''
    ctx.html(`<section class="panel" id="valvePanel">
      <div class="toolLine"><h2 class="fill">${tr('tools.steamFrameWirelessAdapter')}</h2>${picker}${button('refresh',tr('index.refresh'))}</div>
      <div class="toolLine radioState"><i class="dot ${a?.peer?'on':''}"></i><b>${status}</b></div>
      ${a?`<div class="details">
      ${value(tr('tools.device'),a.model)}${value(tr('tools.driver'),a.driver+' · USB 28DE:2432')}
      ${value(tr('tools.pcInterface'),a.name+(a.local?' · '+a.local:''))}
      ${value(tr('app.directLink'),a.peer?(ap||direct?`${tr('index.headset')} `:`${tr('tools.addressToCheck')} `)+a.peer:tr('tools.noAddress'))}
      ${ap?value(tr('tools.valveRadioChannel'),freq(ap)):''}
      ${a.speed?value(tr('tools.windowsLinkSpeed'),a.speed+` ${tr('tools.mbps')}`):''}
      ${wifi?value(tr('tools.headsetWiFi'),wifi.ip+' · '+freq(wifi)):''}
      ${value(tr('tools.currentSession'),direct?tr('app.valveAdapter'):state.connected?(getDevice().viaUsb?'USB-C · ':'Wi-Fi · ')+state.connected:tr('tools.noSshConnection'))}</div>
      <div class="toolLine">${button('direct',direct?tr('tools.viaValveAdapter'):tr('tools.connectViaValve'),direct||!a.enabled||!!a.problem||!a.peer,'blue')}
        ${button('wifi',tr('tools.switchToWiFiButton'),(!direct&&!getDevice().viaUsb)||!wifi)}
        ${missingDriver?'':a.enabled?button('restart',tr('tools.restart'),direct)+button('disable',tr('tools.disableAdapter'),direct):button('enable',tr('tools.enableAdapter'))}</div>
      <p>${tr('tools.theHeadsetKeyIsVerifiedBefore')}</p>
      ${direct?`<p>${tr('tools.switchToWiFiOrDisconnect')}</p>`:''}`:
      `<p>${tr('tools.connectTheOfficialUsbAdapterTo')}</p>`}
      <p id="radioNote" class="toolWarning" role="status" hidden></p></section>
      ${a?.supported&&a.enabled?`<section class="panel"><h2>${tr('tools.regionDiagnostics')}</h2>
      <div class="details">${value(tr('tools.windowsCountry'),state.region||tr('tools.unknown'))}${value(tr('tools.driverCode'),code==='00'?tr('tools.unknownStatus'):code||tr('tools.notChecked'))}</div>
      <div class="toolLine">${button('readRegion',tr('tools.checkRegion'))}${code&&!region?.managed&&state.region&&code!==state.region?button('applyRegion',`${tr('tools.applyWindowsRegion')} `+esc(state.region),direct||regionLocked):''}</div>
      ${region?.managed?`<p>${tr('linux.selfManaged')}</p>`:regionLocked&&code&&state.region&&state.region!==code?`<p>${tr('linux.regionDisconnect')}</p>`:''}
      <p>${tr('tools.ifPairingHangsCheckTheDriver')}</p></section>`:''}
      <section class="panel"><h2>${tr('tools.pairWithSteam')}</h2><p>${tr('tools.openSteamOnYourPcAnd')}</p></section>`)
  }
  async function refresh(force=false){
    if(pending||refreshing||!ctx.live())return
    refreshing=true
    try{
      const data=await get('status')
      if(!ctx.live()||pending)return
      if(force||JSON.stringify(data)!==JSON.stringify(state)){
        if(state&&data.adapters.every(a=>a.id!==selected||!a.enabled))radioCodes.delete(selected)
        state=data;draw()
      }
    }finally{refreshing=false}
  }
  ctx.listen($('work'),'change',e=>{if(e.target.id==='adapterSelect'){selected=e.target.value;draw()}})
  ctx.listen($('work'),'click',async e=>{
    const action=e.target.closest('[data-adapter]')?.dataset.adapter
    if(!action||pending||busy||connecting)return
    if(action==='refresh'){radioCodes.clear();return refresh(true).catch(report)}
    pending=true
    try{
      if(['direct','wifi'].includes(action)){
        const p=getDevice()
        if(!p.fingerprint){
          const peer=state.adapters.find(a=>a.id===selected)?.peer
          go('home')
          if(peer)routeChoice={mode:'direct',id:selected,peer}
          auth();reflect()
          notify(tr('tools.forYourFirstConnectionEnterCredentials'))
          return
        }
        await switchRoute(action,selected,ctx.live)
      }else if(action==='readRegion'||action==='applyRegion'){
        if(action==='applyRegion'&&!await dialog(tr('tools.checkCountryAndChangeRegion'),
          `${tr('tools.windowsRegion')} `+esc(state.region)+tr('tools.confirmThatYouAreInThis'),tr('tools.iConfirm'),false,true))return
        const actual=await get(action,linuxDesktop&&action==='applyRegion'?{endpoint:state.region}:{})
        radioCodes.set(selected,actual)
        if(ctx.live())draw()
        notify(action==='readRegion'?tr('tools.regionCheckComplete'):`${tr('tools.driverConfirmedCountryCode')} `+(actual?.code??actual)+'.')
      }else{
        const verb={restart:tr('tools.restart'),enable:tr('app.enable'),disable:tr('app.disable')}[action]
        if(!verb||!await dialog(verb+` ${tr('tools.valveAdapter')}`,tr('tools.windowsWillAskForPermissionStreaming'),verb,false,true))return
        await get(action)
        radioCodes.delete(selected)
        notify(tr('tools.windowsCompletedTheCommandCheckingAdapter'))
      }
    }catch(error){report(error)}
    finally{
      pending=false
      if(ctx.live())refresh().catch(report)
    }
  })
  await refresh()
  if(ctx.live()){
    timer=setInterval(()=>{if(!document.hidden)refresh().catch(()=>{})},12000)
    ctx.onExit(()=>clearInterval(timer))
  }
}
let powerRun=null
function powerReport(ctx){
  ctx.html(`<section class="panel"><h2>${tr('tools.powerAndTemperatureReadings')}</h2><p>${tr('tools.theReportIncludesOnlyAvailableMeasurements')}</p>
   <div class="toolLine"><select id="powerDuration"><option value="60">${tr('tools.1Minute')}</option><option value="300">${tr('tools.5Minutes')}</option></select>
    <button class="blue" id="measure">${tr('tools.start')}</button><button class="gray" id="saveJson">${tr('tools.saveJson')}</button>
    <button class="gray" id="saveCsv">${tr('tools.saveCsv')}</button><button class="gray" id="saveHtml">${tr('tools.saveHtml')}</button></div>
   <p id="measureNote"></p><div id="meterValues"></div></section>`)
  function draw(){
    const running=powerRun?.running
    $('measure').textContent=running?tr('community.stop'):tr('tools.start')
    $('measureNote').textContent=powerRun?`${tr('tools.samplesCollected')} `+powerRun.items.length+(running?` ${tr('tools.recording')}`:` ${tr('tools.recordingComplete')}`):tr('tools.noReadingsYet')
    $('meterValues').innerHTML=(powerRun?.items.at(-1)?.values||[]).map(([k,v,u])=>`<div class="toolItem"><span class="fill">${esc(k)}</span>${esc(typeof v==='string'?v:measurementText(v,u))}</div>`).join('')
    for(const id of ['saveJson','saveCsv','saveHtml'])$(id).disabled=!powerRun?.items.length
  }
  $('measure').onclick=()=>{
    if(powerRun?.running)powerRun.running=false
    else powerRun={running:true,items:[],end:Date.now()+Number($('powerDuration').value)*1000}
    draw()
  }
  for(const [id,type] of [['saveJson','json'],['saveCsv','csv'],['saveHtml','html']])$(id).onclick=()=>call('report',{type,items:powerRun.items}).then(path=>{if(path)notify(`${tr('tools.reportSaved')} `+path)}).catch(report)
  draw()
  const clock=setInterval(draw,1000);ctx.onExit(()=>clearInterval(clock))
}
function samplePower(){
  if(!powerRun?.running)return
  if(Date.now()>powerRun.end||!online){powerRun.running=false;return}
  const values=[...samples.values()].filter(m=>['power','temp'].includes(m.kind)&&available(m)).map(m=>{
    const value=reading(m),state=indicator(m,value)
    return [m.label,state??value,state===null?m.unit:'']
  })
  powerRun.items.push({time:new Date().toISOString(),values})
}
async function flatpakPage(ctx){
  ctx.html(`<section class="panel"><h2>${tr('tools.linuxApps')}</h2><div class="toolLine"><input class="fill" id="fpTerm" type="search" placeholder="${tr('tools.forExampleMoonlightOrVlc')}"><button class="blue" id="fpFind">${tr('tools.searchFlathub')}</button>
   <button class="gray" data-tool="linuxApps">${tr('app.installedTab')}</button></div><div id="fpRows">${tr('tools.loading')}</div></section>`)
  async function render(task,query){
    const rows=await toolRequest('flatpaks',{task,query})
    if(!ctx.live())return
    $('fpRows').innerHTML=rows.map((r,i)=>`<div class="toolItem"><div class="fill"><b>${esc(r.name)}</b><small>${esc(r.id)} · ${esc(r.version)}</small></div>
      ${task==='list'?`<button class="blue" data-fp="run" data-num="${i}">${tr('app.open')}</button><button class="gray" data-fp="uninstall" data-num="${i}">${tr('app.delete')}</button>`:`<button class="blue" data-fp="install" data-num="${i}">${tr('index.install')}</button>`}</div>`).join('')||`<p>${tr('tools.noAppsFound')}</p>`
    $('fpRows').onclick=async e=>{
      const b=e.target.closest('[data-fp]')
      if(!b)return
      const {id:app,scope}=rows[+b.dataset.num],task=b.dataset.fp
      const detail=task==='install'?tr('tools.installForTheCurrentUserFlathub'):
        scope==='system'?tr('tools.installedForAllUsersYouMay'):tr('tools.willBeRemovedForTheCurrent')
      if(task!=='run'&&!await dialog(b.textContent+` ${tr('tools.app')}`,esc(app)+'\n\n'+detail,b.textContent,false,task==='uninstall'))return
      b.disabled=true
      try{await toolRequest('flatpaks',{task,app,scope});if(ctx.live())renderTool('linuxApps')}catch(e){report(e)}finally{b.disabled=false}
    }
  }
  $('fpFind').onclick=()=>render('search',$('fpTerm').value).catch(report)
  await render('list')
}
