'use strict'
const metaGuide=`<details id="tokenHelp"><summary>${tr('meta.howToGetAQuestLibrary')}</summary>
  <ol>
    <li>${tr('meta.openThe')} <a target="_blank" rel="noopener noreferrer" href="https://developers.meta.com/vr/manage/">${tr('meta.metaHorizonDashboard')}</a> ${tr('meta.inYourBrowserSignInWith')}</li>
    <li>${tr('meta.onTheLeftSelect')} <b>Account → Account settings</b> ${tr('meta.accountAccountSettings')}</li>
    <li>${tr('meta.under')} <b>Get Oculus platform utility token</b> ${tr('meta.selectAPlatformIfNeededAnd')} <b>Generate token</b>${tr('meta.useYourAccountTokenAppSpecific')}</li>
    <li>${tr('meta.copyTheEntireValuePasteIt')}</li>
  </ol>
  <p>${tr('meta.ifTheButtonIsMissingIn')} <a target="_blank" rel="noopener noreferrer" href="https://developers.meta.com/vr/resources/publish-reference-platform-command-line-utility/">${tr('meta.officialMetaUtility')}</a> ${tr('meta.forWindowsRun')} <code>${linuxDesktop?'./ovr-platform-util':'.\\ovr-platform-util.exe'} get-access-token</code> ${tr('meta.inPowershellFromTheUtilityFolder')}</p>
  <p class="toolWarning">${tr('meta.theTokenGrantsAccountAccessKeep')}</p>
</details>`
const metaCall=(action,params={})=>call('meta',{action,...params})
let framePortPreview
function profileChanges(data){
  const kinds={changed:tr('meta.updated'),added:tr('meta.added'),removed:tr('meta.removed')}
  return Object.entries(kinds).map(([kind,label])=>{
    const names=data.profiles.filter(p=>p.kind===kind).map(p=>p.title)
    return names.length?label+' ('+names.length+')\n'+names.join(' · '):''
  }).filter(Boolean).join('\n\n')||tr('meta.launchAndCompatibilitySettingsHaveNot')
}
function profileState(item,profile){
  if(!item||item.metaLegacy||!item.metaPackage)return ''
  if(!profile)return item.metaProfile&&item.metaProfile!=='auto'?tr('meta.profileRemovedFromDatabase'):''
  if(item.metaPackage!==profile.package)return ''
  if(item.metaProfile===profile.profile)return ''
  if(profile.newer)return `${tr('meta.requiresFrameport')} `+profile.minimum
  return item.metaProfile&&item.metaProfile!=='auto'?tr('meta.profileUpdated'):tr('meta.profileAvailable')
}
// Only the public catalog tree and game YAML are requested. Never send the list of purchases.
async function checkProfiles(ctx,state){
  if(!state.checkUpdates)return
  const revision=state.catalogRevision
  if(framePortPreview?.revision!==revision||Date.now()-framePortPreview.time>86400000)
    framePortPreview={revision,time:Date.now(),request:call('framePort',{action:'preview'}).catch(()=>null)}
  const check=framePortPreview,data=await check.request
  if((ctx&&!ctx.live())||check!==framePortPreview)return
  if(!data){framePortPreview=null;return}
  if(!data.changes&&!data.removed)return
  const count=data.profiles.length
  const message=count?`${tr('meta.frameportProfileChanges')} `+count:tr('meta.frameportDatabaseUpdateAvailable')
  const button=$('checkFramePort')
  if(button){button.textContent=message;button.className='blue'}
  if(!check.notified){
    check.notified=true
    const names=data.profiles.filter(p=>p.kind==='changed').map(p=>p.title)
    notify(names.length?`${tr('meta.frameportProfilesUpdated')} `+names.slice(0,3).join(', ')+(names.length>3?` ${tr('meta.andAnother')} `+(names.length-3):''):message,
      false,null,{label:tr('steam.details'),run:()=>{if(!$('dialog').open)framePortUpdates().catch(report)}})
  }
}
async function framePortUpdates(){
  if(busy)throw new Error(tr('meta.finishTheCurrentOperationFirst'))
  const box=$('dialog')
  const closed=dialog(tr('meta.frameportDatabase'),`<div id="catalogStatus" role="status">${tr('meta.checkingGithubForUpdates')}</div>`)
  const status=$('catalogStatus')
  const live=()=>box.open&&status.isConnected
  let latest
  const describe=data=>data.count+` ${tr('meta.questPackagesDatabaseVersion')} `+data.revision.slice(0,8)+
    (data.skipped?`\n${tr('meta.someGames')}`+data.skipped+tr('meta.needANewerPatcherRatingsAre'):'')
  try{
    latest=await call('framePort',{action:'preview'})
    if(!live())return
    if(!latest.changes&&!latest.removed){
      status.textContent=`${tr('meta.yourDatabaseIsUpToDate')}\n\n`+describe(latest)
      return
    }
    status.textContent=`${tr('meta.availableDatabase')} `+latest.revision.slice(0,8)+`${tr('meta.changedEntries')} `+(latest.changes+latest.removed)+
      '.\n\n'+profileChanges(latest)+`\n\n${tr('meta.thisUpdatesRatingsLaunchOptionsAnd')}`
    const apply=document.createElement('button')
    apply.className='blue'
    apply.textContent=tr('meta.updateDatabase')
    apply.onclick=()=>box.close('yes')
    box.querySelector('.dialogbar').prepend(apply)
    if(!await closed)return
    if(busy)throw new Error(tr('meta.finishTheCurrentOperationFirst'))
  }catch(e){if(live())status.textContent=e.message;else report(e);return}
  busy=true;sync()
  try{
    notify(tr('meta.downloadingAndCheckingFrameportEntries'))
    const result=await call('framePort',{action:'update',tree:latest.tree})
    framePortPreview=null
    const button=$('checkFramePort')
    if(button){button.className='gray';button.textContent=tr('meta.checkForUpdates')}
    if(active==='tool'&&toolPage==='metaLibrary'){
      if($('metaToken'))$('catalogVersion').textContent=describe(result).split('\n')[0]
      else renderTool('metaLibrary')
    }
    notify(`${tr('meta.frameportDatabaseUpdatedProfilesChanged')} `+result.profiles.length)
    if(result.profiles.length&&!box.open)
      dialog(tr('meta.frameportProfileChangesTitle'),'<div class="profileSummary">'+esc(profileChanges(result))+'</div>\n\n'+esc(describe(result))+
        `\n\n${tr('meta.forInstalledGamesOpenMetaAnd')}`)
  }finally{busy=false;sync()}
}
let metaSearch=''
async function metaLibraryPage(ctx){
  const state=await metaCall('state')
  if(!ctx.live())return
  const label=`<div class="toolLine"><h2>${tr('meta.myMetaLibrary')}</h2><span class="toolBadge">${tr('meta.experimentalFeature')}</span></div>`
  const database=`<div class="toolLine frameDb"><span class="fill">FramePort · <span id="catalogVersion">${state.catalogCount} ${tr('meta.questPackagesDatabaseVersion')} ${esc(state.catalogRevision.slice(0,8))}</span></span>
    <button class="gray" id="checkFramePort" data-act="framePort">${icon('refresh')} ${tr('meta.checkForUpdates')}</button></div>`
  function problem(message){
    if(ctx.live()){$('metaNote').textContent=message;$('metaNote').hidden=!message}
  }
  let pending=false
  async function run(task){
    if(pending||!ctx.live())return
    pending=true
    const buttons=all('#metaLib button').map(b=>[b,b.disabled])
    buttons.forEach(([b])=>b.disabled=true)
    try{
      problem('')
      await task()
    }catch(error){if(ctx.live())problem(error.message);else report(error)}
    finally{
      pending=false
      if(ctx.live()){buttons.forEach(([b,disabled])=>b.disabled=disabled);updateForm()}
    }
  }
  const reopen=()=>{if(ctx.live())renderTool('metaLibrary')}
  function launchMessage(result){
    if(result?.state==='ok')return tr('meta.framePortVerified')
    if(result?.state==='custom')return tr('meta.framePortCustom')
    return tr('meta.framePortRetry')
  }
  function shortcutMessage(result){
    if(result?.state==='custom')return tr('meta.steamAlreadyHasADifferentTitle')
    if(result?.state!=='ok')return tr('meta.steamDidNotConfirmTheChanges')
    if(!result.artwork)return tr('meta.titleSavedClickUpdateSteamArtwork')
    return tr('meta.titleAndCoverSavedToSteam')
  }
  const disconnect=()=>run(async()=>{
    if(!await dialog(tr('meta.disconnectMetaAccount'),tr('meta.theTokenWillBeDeletedFrom'),tr('app.disable'),false,true))return
    await metaCall('disconnect')
    metaSearch=''
    reopen()
  })
  function updateForm(){
    if(!ctx.live()||!$('metaConnect'))return
    $('metaConnect').disabled=pending||!$('metaConsent').checked||!$('metaToken').value.trim()
  }
  if(!state.connected){
    ctx.html(`<section class="panel" id="metaLib">${label}
      <p>${tr('meta.connectYourAccountToViewQuest')}</p>
      ${state.remembered?`<div class="toolLine"><button class="blue" id="metaResume">${tr('meta.connectWithSavedToken')}</button><button class="gray" id="metaForget">${tr('meta.forgetToken')}</button></div>`:''}
      <div class="metaAuth">
        <label for="metaToken">${state.remembered?tr('meta.replaceToken'):tr('meta.metaAccountToken')}</label>
        <div class="toolLine"><input class="fill" id="metaToken" type="password" placeholder="${tr('meta.startsWithOcOrFrl')}" maxlength="8192" autocomplete="off" spellcheck="false">
        <button id="metaConnect" class="blue" disabled>${tr('meta.connect')}</button></div>
        <div class="metaChecks"><label><input id="metaConsent" type="checkbox"><span>${tr('meta.allowPurchaseChecksThroughTheUnofficial')}</span></label>
        <label><input id="metaRemember" type="checkbox"><span>${tr('meta.saveAnEncryptedTokenOnThis')}</span></label></div>
      </div>
      <p class="toolWarning" id="metaNote" role="status" hidden></p>
      ${metaGuide}
      <p>${tr('meta.theTokenIsSentOnlyTo')}</p>
      <p>${tr('meta.gamesRetainTheirOriginalLicenseChecks')}</p>
      ${database}</section>`)
    checkProfiles(ctx,state)
    if(state.restoreNotice)problem(state.restoreNotice)
    const field=$('metaToken')
    field.oninput=$('metaConsent').onchange=updateForm
    field.onkeydown=e=>{if(e.key==='Enter')$('metaConnect').click()}
    ctx.onExit(()=>{field.value=''})
    $('metaConnect').onclick=()=>run(async()=>{
      const token=field.value.trim()
      field.value=''
      field.disabled=true
      problem(tr('meta.checkingQuestGameAccess'))
      try{
        await metaCall('connect',{token,remember:$('metaRemember').checked,consent:$('metaConsent').checked})
        reopen()
      }finally{field.disabled=false}
    })
    if(state.remembered){
      $('metaResume').onclick=()=>run(async()=>{problem(tr('meta.loadingGames'));await metaCall('restore');reopen()})
      $('metaForget').onclick=disconnect
    }
    return
  }
  ctx.html(`<div id="metaLib">
    <div class="toolLine storeBar"><input class="fill" type="search" id="metaSearch" placeholder="${tr('meta.searchQuestLibrary')}" value="${esc(metaSearch)}">
      <button class="gray" id="metaReload">${tr('index.refresh')}</button>
      <label><input id="metaMissing" type="checkbox"> ${tr('steam.notInstalled')}</label>
      <button class="gray" id="metaDisconnect">${tr('app.disable')}</button></div>
    <div class="frameChoices" role="group" aria-label="${tr('meta.compatibilityFromFrameport')}"><b>Steam Frame</b><div id="frameRatings"></div></div>
    ${database}
    <p id="metaSummary"></p><p id="metaNote" class="toolWarning" role="status" hidden></p>
    <div id="metaRows"></div><button id="metaMore" class="gray" hidden>${tr('catalog.showMore')}</button>
    <p>${tr('meta.otherGameVersionsMayBehaveDifferently')}</p>
    </div>`)
  checkProfiles(ctx,state)
  $('metaDisconnect').onclick=disconnect
  $('metaReload').onclick=()=>run(async()=>{problem(tr('meta.refreshingGames'));await metaCall('refresh');reopen()})
  const installed=new Map(),details=new Map(),byId=new Map(state.items.map(g=>[g.id,g]))
  const scores={works:'3',issues:'2',unsupported:'1',unknown:'0'}
  const labels={'':tr('steam.allGames'),'3':tr('catalog.works'),'2':tr('catalog.limited'),'1':tr('meta.doesNotLaunch'),'0':tr('catalog.unrated')}
  const score=g=>scores[g.compatibility?.status]||'0'
  for(const g of state.items)Object.assign(g,{source:'Meta',name:g.title,rating:labels[score(g)]})
  const note=g=>{
    const c=g.compatibility
    const tested=c?.version?` ${tr('meta.testedVersion')} `+c.version:''
    const date=c?.date?.replace(/^(\d{4})-(\d{2})-(\d{2})$/,'$3.$2.$1')
    return 'FramePort · '+labels[score(g)]+tested+(date?' · '+date:'')+
      (c?.newer?`\n${tr('meta.thisProfileRequiresFrameport')} `+c.minimum+` ${tr('meta.orLater')}`:'')+
      (c?.features?.length?'\n'+c.features.join(' · '):'')+
      (c&&!g.package?`\n${tr('meta.matchedByTitleMetaDidNot')}`:'')
  }
  function info(id){
    if(!details.has(id))details.set(id,call('metaCard',{id}).catch(()=>null))
    return details.get(id)
  }
  const load=async button=>{
    const id=button.dataset.metaCover,g=byId.get(id)
    g.card=await info(id)
    if(ctx.live()&&button.isConnected)paintCover(button,g)
  }
  const observer=new IntersectionObserver(entries=>{
    for(const entry of entries)if(entry.isIntersecting&&entry.target.isConnected){
      observer.unobserve(entry.target)
      load(entry.target)
    }
  },{root:$('toolStage'),rootMargin:'160px'})
  ctx.listen($('toolStage'),'scroll',hideDescription)
  ctx.onExit(()=>{observer.disconnect();hideDescription();details.clear()})
  function bind(button){
    const show=()=>{
      hideDescription()
      hovered=button
      const g=byId.get(button.dataset.metaCover)
      load(button)
      popupTimer=setTimeout(()=>describe(button,g),200)
    }
    button.onmouseenter=button.onfocus=show
    button.onmouseleave=button.onblur=()=>{if(hovered===button)hideDescription()}
    observer.observe(button)
  }
  let limit=40,filter=''
  function paint(){
    if(!ctx.live())return
    hideDescription()
    observer.disconnect()
    metaSearch=$('metaSearch').value
    const search=metaSearch.toLowerCase().trim()
    const rows=state.items.filter(g=>(!filter||score(g)===filter)&&(!$('metaMissing').checked||!installed.has(g.id))&&
      (g.title.toLowerCase().includes(search)||g.package.toLowerCase().includes(search)||g.id.includes(search)))
    $('frameRatings').innerHTML=['','3','2','1','0'].map(id=>'<button data-compat="'+id+'" aria-pressed="'+(filter===id)+'">'+labels[id]+'</button>').join('')
    $('metaSummary').textContent=`${tr('meta.questLibrary')} `+rows.length+` ${tr('app.of')} `+state.items.length+' · '+(state.remembered?tr('meta.tokenSaved'):tr('meta.signedInUntilExit'))+
      (online?'':` ${tr('steam.connectHeadsetToInstall')}`)
    $('metaRows').innerHTML=rows.slice(0,limit).map(g=>{
      const found=installed.get(g.id),title=esc(g.title)
      const hint=profileState(found,g.compatibility)
      const apply=hint&&g.available&&g.compatibility&&!g.compatibility.newer
      const action=found?.metaLegacy?`<button class="blue" data-quest-repair="${g.id}">${tr('meta.repairInstallation')}</button>`:
        found?`<button class="green" data-launch-quest="${g.id}">${icon('play')} ${tr('app.play')}</button>`:
        g.available?`<button class="blue" data-quest="${g.id}" ${!online||busy?'disabled':''}>${tr('index.install')}</button>`:
          `<button class="gray" disabled>${tr('meta.noBuild')}</button>`
      return `<article class="library questGame">
        <button class="cover" data-meta-cover="${g.id}" data-quest-info="${g.id}" aria-label="${tr('app.gameDescription')} ${title}">${icon('game')}<span>${title}</span></button>
        <div class="gameInfo"><b title="${title}">${title}</b><div class="gameMeta">
        <span data-score="${score(g)}" title="${esc(note(g))}">${labels[score(g)]}</span>
        <small>${found?tr('catalog.installed'):g.size?size(g.size):'Quest'}</small></div>
        ${hint?'<span class="profileHint">'+esc(hint)+'</span>':''}
        <div class="gameActions">${action}<button class="gray" data-quest-info="${g.id}">${tr('steam.details')}</button>
        ${apply?`<button class="blue applyProfile" data-quest-profile="${g.id}">${tr('meta.applyProfile')}</button>`:''}
        ${found?.metaProfile&&!found.metaLegacy?`<button class="gray" data-quest-launch-fix="${g.id}">${tr('meta.repairLaunch')}</button>`:''}
        ${found?.metaNeedsShortcut&&!found.metaLegacy?`<button class="gray" data-quest-repair="${g.id}">${tr('meta.updateSteamArtwork')}</button>`:''}</div></div></article>`
    }).join('')||empty(state.items.length?tr('meta.noMatchesChangeYourSearchOr'):tr('meta.metaReturnedNoAvailableQuestGames'),false,'game')
    all('#metaRows [data-meta-cover]').forEach(bind)
    $('metaMore').hidden=rows.length<=limit
  }
  $('metaSearch').oninput=$('metaMissing').onchange=()=>{limit=40;paint()}
  $('metaMore').onclick=()=>{limit+=40;paint()}
  $('frameRatings').onclick=e=>{
    const b=e.target.closest('[data-compat]')
    if(!b)return
    filter=b.dataset.compat;limit=40;paint()
    $('frameRatings').querySelector('[aria-pressed=true]').focus({preventScroll:true})
  }
  if(online){
    try{
      const inv=await call('library')
      inv.games.forEach((g,slot)=>{
        if(g.source!=='Devkit'||!g.metaId)return
        installed.set(g.metaId,{...g,slot})
        const game=byId.get(g.metaId)
        if(game&&g.metaPackage&&Object.hasOwn(inv.profiles||{},g.metaPackage))
          game.compatibility=inv.profiles[g.metaPackage]
      })
    }catch(e){problem(e.message)}
  }
  if(!ctx.live())return
  paint()
  $('metaRows').onclick=async e=>{
    const button=e.target.closest('button')
    if(!button||pending)return
    if(button.dataset.questInfo){
      const game=byId.get(button.dataset.questInfo)
      hideDescription()
      const item=installed.get(game.id)
      const text=`<p id="metaDescription">${tr('app.loadingDescriptionFromMeta')}</p>${esc(note(game))}\n\n${esc([game.package||'Quest',game.version,game.size?size(game.size):''].filter(Boolean).join(' · '))}`+
        (item?.metaProfile?`\n\n${tr('meta.installedFrameportProfile')} `+esc(item.metaFramePort)+` ${tr('meta.database')} `+esc(item.metaRevision.slice(0,8))+(item.metaAlternate?` ${tr('meta.alternateBuild')}`:''):'')+
        (game.compatibility?.notes?`\n\n${tr('meta.frameportNoteOriginal')}\n`+esc(game.compatibility.notes):'')
      if($('dialog').open)return
      const closed=dialog(game.title,text)
      const line=$('metaDescription')
      info(game.id).then(card=>{if(line.isConnected)line.textContent=card?.description||tr('app.metaStoreDescriptionUnavailable')})
      return closed
    }
    if(!online||busy)return
    const id=button.dataset.quest||button.dataset.launchQuest||button.dataset.questRepair||button.dataset.questLaunchFix||button.dataset.questProfile
    const game=byId.get(id)
    if(!game)return
    run(async()=>{
      const item=installed.get(id)
      if(item&&!button.dataset.questProfile){
        if(button.dataset.launchQuest){
          if(!item.launchId)throw new Error(tr('meta.steamShortcutMissingForThisGame'))
          if(await playGame(item,true))notify(tr('meta.launchRequestedInSteam'))
        }else if(button.dataset.questRepair||button.dataset.questLaunchFix){
          const repairLaunch=!!button.dataset.questLaunchFix
          const change=repairLaunch?tr('meta.repairLaunchDetails'):item.metaLegacy?tr('meta.closeTheGameTheAssetsFolder'):''
          const artwork=!repairLaunch&&item.metaNeedsShortcut?tr('meta.theMetaTitleAndCoverWill'):''
          if(!await dialog(tr('meta.update')+game.title+tr('app.closeQuote')+'?', [change,artwork].filter(Boolean).join('\n\n'),tr('app.continue')))return
          if(!ctx.live()||!online||busy)return
          busy=true;sync()
          try{
            problem(tr('meta.checkingInstallationAndSteamShortcut'))
            const result=await call('metaRepair',{id,slot:item.slot,confirmed:true,repairLaunch})
            problem('')
            notify([result.count?`${tr('meta.filesReadyToLaunch')} `+result.count+'.':'',repairLaunch?launchMessage(result.launch):result.decorate?shortcutMessage(result.shortcut):''].filter(Boolean).join(' '))
            panes.remote.ready=false
            reopen()
          }finally{busy=false;sync()}
        }
        return
      }
      problem(tr('meta.gettingInstallationDetails'))
      const detail=await metaCall('details',{id})
      if(!ctx.live())return
      problem('')
      const compatibility=item&&!detail.package?game.compatibility:detail.compatibility
      const summary=note({...game,package:detail.package,compatibility})
      const applying=!!item
      const sizeWarning=(applying?detail.apkVerified:detail.verified)?'':'\n\n<strong>'+esc(tr('meta.sizeOnlyWarning'))+'</strong>'
      const selected=compatibility?.newer?'disabled':compatibility?.status==='unsupported'?'':'checked'
      const setup=tr('meta.frameportWillApplyLaunchSettingsAnd')+' '+tr('meta.framePortAutoLaunch')
      if(applying){
        if(!compatibility||compatibility.package!==item.metaPackage||compatibility.newer||detail.build!==item.metaBuild)
          throw new Error(tr('meta.noProfileMatchesTheInstalledVersion'))
        if(!await dialog(tr('meta.applyProfileTitle')+game.title+tr('app.closeQuote')+'?',esc(summary)+sizeWarning+`\n\n${tr('meta.closeTheGameThisUpdatesSettings')}\n\n`+setup,tr('meta.applyProfile')))return
      }else if(!await dialog(tr('app.install')+game.title+tr('app.closeQuote')+'?',esc(detail.version||'Quest')+' · '+(detail.bytes?size(detail.bytes):tr('meta.sizeUnknown'))+` ${tr('meta.files')} `+detail.parts+
        sizeWarning+'\n\nSteam Frame · Lepton\n\n'+esc(summary)+
        (compatibility?.original?`\n${tr('meta.thisProfileUsesTheOriginalApk')}`:'')+
        '\n<label class="metaPatch"><input id="metaPatch" type="checkbox" '+selected+`><span>${tr('meta.applyFrameportProfile')} `+esc(state.framePort)+
        '<small>'+setup+'</small></span></label>'+
        tr('meta.leaveThisOffToInstallThe')+
        (detail.parts>1?`\n\n${tr('meta.additionalFilesWillBeInstalledWith')}`:''),tr('index.install')))return
      if(!ctx.live()||busy||!online)return
      const patch=applying||$('metaPatch').checked
      busy=true;sync()
      transferStatus(tr('meta.preparingMetaDownload'))
      $('cancel').hidden=false
      try{
        const result=await call('metaInstall',{id,build:detail.build,patch,profileUpdate:applying,confirmed:true,slot:item?.slot})
        const installedText=applying?tr('meta.profileAppliedTo')+game.title+tr('app.closeQuote')+'.':result.profile?tr('meta.gameInstalledWithAFrameportProfile'):tr('meta.gameInstalledOnHeadset')
        if(patch&&result.launch?.state!=='ok'){
          await dialog(game.title,esc(installedText)+'\n\n'+esc(launchMessage(result.launch)))
        }else notify([installedText,patch?launchMessage(result.launch):'',shortcutMessage(result.shortcut)].filter(Boolean).join(' '))
        panes.remote.ready=false
        reopen()
      }finally{
        busy=false;sync()
        transferStatus(null);$('cancel').hidden=true
      }
    })
  }
}
