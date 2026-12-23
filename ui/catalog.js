'use strict'
let fdQuery='',fdCategory='',fdIndex=null,installedFilter='all',installedQuery='',storeQuery=''
const packageWarnings={NonFreeNet:tr('catalog.dependsOnAProprietaryNetworkService'),TetheredNet:tr('catalog.usesASpecificServer'),
  Tracking:tr('catalog.mayTrackUserActivity'),NonFreeAssets:tr('catalog.containsProprietaryAssets'),
  NoSourceSince:tr('catalog.sourceCodeNoLongerAvailable'),NonFreeDep:tr('catalog.hasProprietaryDependencies'),Ads:tr('catalog.containsAds'),NonFreeAdd:tr('catalog.promotesProprietaryAddOns')}
function gameImport(){
  return `<section class="panel" id="androidBackup"><h2>${tr('catalog.importAndroidGame')}</h2>
  <p>${tr('catalog.selectAnApkAGameFolder')}</p>
  <div class="toolLine"><button class="blue" id="androidBackupChoose">${tr('catalog.chooseGameFiles')}</button><button class="gray" data-page="installer">${tr('catalog.openInstaller')}</button></div>
  <p>${tr('catalog.dropAFolderOrApkOnto')}</p></section>`
}
async function androidStore(ctx){
  fdIndex??=await call('catalogue')
  let reports=await call('androidReports')
  if(!ctx.live())return
  const apps=fdIndex.apps
  let sdk=30,observed=new Map()
  const key=a=>a.id+'/'+a.sha256
  const verdict=a=>reports[key(a)]?.status||(observed.get(a.id)===a.version?'active':a.minSdk>sdk?'newer':
    a.warnings.some(w=>['NonFreeDep','NonFreeNet','TetheredNet'].includes(w))?'services':'eligible')
  const badges={ok:tr('catalog.works'),limited:tr('catalog.limited'),failed:tr('catalog.doesNotWork'),active:tr('catalog.launchDetected'),eligible:tr('catalog.meetsRequirements'),newer:tr('catalog.needsNewerAndroid'),services:tr('catalog.checkDependencies')}
  const summary=a=>{
    const report=reports[key(a)],status=verdict(a)
    return `<button class="compatMark ${status}" data-note="${esc(a.id)}" title="${tr('catalog.rateCompatibilityAndAddANote')}">${badges[status]}${report?` ${tr('catalog.myRating')}`:''}</button>
      ${report?`<small class="fdNote">${new Date(report.time).toLocaleDateString(uiLocale)}${report.notes?' · '+esc(report.notes):''}</small>`:''}`
  }
  const categories=[...new Set(apps.flatMap(a=>a.categories))].sort((a,b)=>a.localeCompare(b,uiLocale))
  ctx.html(`<section class="panel" id="fccShelf">
    <div class="toolLine fdHeading"><h2>${tr('catalog.androidApps')}</h2><output id="fdCount"></output>
    <div class="toolLine"><button class="gray" id="checkAndroid">${tr('catalog.checkRunningApps')}</button><button class="gray" id="toImport">${tr('catalog.importGame')}</button></div></div>
    <div class="toolLine"><input id="fdSearch" class="fill" type="search" placeholder="${tr('catalog.searchApps')}" value="${esc(fdQuery)}">
    <select id="fdCategory" aria-label="${tr('catalog.category')}"><option value="">${tr('community.allCategories')}</option>${categories.map(c=>`<option>${esc(c)}</option>`).join('')}</select>
    <select id="fdRating" aria-label="${tr('catalog.leptonCompatibility')}"><option value="">${tr('catalog.anyCompatibility')}</option><option value="mine">${tr('catalog.myTests')}</option>${Object.entries(badges).map(([v,n])=>`<option value="${v}">${n}</option>`).join('')}</select></div>
    <p>${tr('catalog.fDroidAsOf')} ${new Date(fdIndex.stamp).toLocaleDateString(uiLocale)} · <span id="sdkLabel">Lepton 11, API 30</span>${tr('catalog.apkRequirementsDoNotGuaranteeA')}</p>
    <p id="activeNote" role="status" hidden></p>
    <div class="appGrid" id="fdRows"></div><button id="fdMore" class="gray">${tr('catalog.showMore')}</button>
    </section>${gameImport()}`)
  $('fdCategory').value=fdCategory
  let limit=40,filtered=[]
  function refresh(){
    fdQuery=$('fdSearch').value;fdCategory=$('fdCategory').value
    const text=fdQuery.toLowerCase().trim()
    const filter=$('fdRating').value
    filtered=apps.filter(a=>(!filter||(filter==='mine'?reports[key(a)]:filter===verdict(a)))&&(!fdCategory||a.categories.includes(fdCategory))&&[a.name,a.id,a.summary,...a.categories].some(s=>s.toLowerCase().includes(text)))
    $('fdCount').textContent=filtered.length+` ${tr('app.of')} `+apps.length
    $('fdRows').innerHTML=filtered.slice(0,limit).map((a,i)=>{
      const iconPath=/^\/[a-zA-Z0-9._/=-]+\.(png|webp|jpg)$/i.test(a.icon)&&!a.icon.includes('..')?a.icon:''
      return `<article class="appTile"><div class="toolLine">
      ${iconPath&&navigator.onLine?`<img loading="lazy" referrerpolicy="no-referrer" src="https://f-droid.org/repo${esc(iconPath)}" alt="">`:icon('android')}
      <b>${esc(a.name)}</b></div><small title="${esc(a.categories.join(' · '))}">${esc(a.id)}</small>
      <p>${esc(a.summary||a.categories.join(' · '))}</p>
      <small>${esc(a.version)} · API ${a.minSdk}<br>${a.arm?'ARM64':tr('catalog.noNativeLibraries')} · ${size(a.size)}</small>
      ${summary(a)}
      <button data-package="${i}" class="blue">${tr('index.install')}</button></article>`
    }).join('')||`<p>${tr('catalog.noAppsMatchThisSearch')}</p>`
    $('fdRows').querySelectorAll('img').forEach(img=>img.onerror=()=>{img.outerHTML=icon('android')})
    $('fdMore').hidden=limit>=filtered.length
  }
  $('fdSearch').oninput=$('fdCategory').onchange=$('fdRating').onchange=()=>{limit=40;refresh()}
  $('fdMore').onclick=()=>{limit+=40;refresh()}
  $('fdRows').onclick=async e=>{
    const note=e.target.closest('[data-note]')
    if(note){
      const a=apps.find(x=>x.id===note.dataset.note),prev=reports[key(a)]
      const deps=a.warnings.map(x=>packageWarnings[x]||x).join(', ')
      if(!await dialog(a.name,`<p>${esc(a.id)} · ${esc(a.version)} · Android API ${a.minSdk}</p>
        <p>${a.minSdk>sdk?tr('catalog.leptonSAndroidVersionIsBelow'):tr('catalog.compatibleAndroidVersionAndArchitecture')} ${esc(deps)}</p>
        <label>${tr('catalog.myResult')}<select id="fdResult">${['ok','limited','failed','clear'].map(v=>`<option value="${v}" ${(prev?.status||'clear')===v?'selected':''}>${badges[v]||tr('catalog.unrated')}</option>`).join('')}</select></label>
        <label>${tr('catalog.note')}<input id="fdNotes" maxlength="400" value="${esc(prev?.notes||'')}"></label>`,tr('catalog.save')))return
      try{
        reports=await call('androidReports',{id:a.id,hash:a.sha256,status:$('fdResult').value,notes:$('fdNotes').value})
        if(ctx.live())refresh()
      }catch(err){report(err)}
      return
    }
    const b=e.target.closest('[data-package]')
    if(!b||busy)return
    if(!online)return notify(tr('catalog.connectTheHeadsetToInstall'))
    const a=filtered[+b.dataset.package]
    if(!await dialog(tr('app.install')+a.name+tr('app.closeQuote')+'?',esc(a.id)+'\n'+esc(a.version)+' · '+size(a.size)+' · Android API '+a.minSdk+
      `\n\n${tr('catalog.theAppWillBeDownloadedFrom')}`+
      (a.warnings.length?`\n\n${tr('catalog.packageDetails')} `+esc(a.warnings.map(x=>packageWarnings[x]||x).join(', ')):''),tr('index.install')))return
    await toolJob('fdroid',{id:a.id},tr('catalog.appAddedToSteam'))
  }
  $('checkAndroid').disabled=!online
  $('checkAndroid').onclick=async()=>{
    const button=$('checkAndroid'),line=$('activeNote')
    button.disabled=true;line.hidden=false;line.textContent=tr('catalog.checkingActiveLeptonWindows')
    try{
      const active=await toolRequest('androidChecks')
      if(!ctx.live())return
      observed=new Map(active.map(a=>[a.id,a.version]))
      if(active.length){sdk=active[0].sdk;$('sdkLabel').textContent='Lepton · API '+sdk}
      const count=apps.filter(a=>observed.get(a.id)===a.version).length
      line.textContent=count?`${tr('catalog.activeCatalogVersionsFound')} `+count+tr('catalog.rateTheAppAfterTestingIt'):tr('catalog.noMatchingVersionsInActiveWindows')
      refresh()
    }catch(e){line.textContent=e.message}finally{button.disabled=false}
  }
  $('toImport').onclick=()=>$('androidBackup').scrollIntoView()
  $('androidBackupChoose').onclick=()=>selectAndroid().catch(report)
  refresh()
}
async function selectAndroid(){
  const file=await call('pick',{kind:'android'})
  if(file){go('installer');await inspect('file',file)}
}
const appIdentity=g=>JSON.stringify([g.source,g.path||g.appId||'',g.name])
async function installedApps(ctx,android){
  const [inventory,active]=await Promise.all([call('library'),call('runningGames').catch(()=>[])])
  if(!ctx.live())return
  const rows=inventory.games.filter(g=>android?g.runtime==='lepton'||g.source==='Lepton':!['Steam',tr('app.steamRuntimes')].includes(displayLabel(g.source)))
  const fdApps=new Map()
  if(!android&&rows.some(g=>/^APK_/i.test(g.name))){
    fdIndex??=await call('catalogue').catch(()=>null)
    if(!ctx.live())return
    for(const a of fdIndex?.apps||[]){
      const key='APK_'+a.id.replace(/[^A-Za-z0-9]/g,'_').slice(0,49)+'_'+a.sha256.slice(0,6)
      fdApps.set(key.toLowerCase(),a)
    }
  }
  const metadata=g=>fdApps.get(g.name.toLowerCase())
  const caption=g=>metadata(g)?.name||g.name
  const live=g=>active.some(a=>a.appId===g.launchId||a.devkitId===g.name)
  const imported=g=>g.source!=='Devkit'
  const software=g=>layout.software[appIdentity(g)]??g.software??(metadata(g)?!metadata(g).isGame:!g.metaId&&(
    g.source==='Flatpak'||g.flat===true||/^(APK_|SteamVR|Proton|VLC|Firefox|Discord|Chrome|Moonlight|OBS Studio|Spotify|Telegram|Steam Link|KDE Connect)/i.test(g.name)))
  const filters={all:tr('catalog.allApps'),vr:'VR',flat:tr('catalog.flatScreen'),running:tr('app.runningTab'),imported:tr('catalog.imported')}
  ctx.html(`<section id="androidLibrary" class="panel">
    <div class="toolLine"><div class="fill"><h2>${android?tr('catalog.installedApps'):tr('catalog.addedGames')}</h2><small id="libSummary"></small></div>
    <input id="libQ" placeholder="${tr('catalog.searchInstalledApps')}" type="search" value="${esc(installedQuery)}">
    <details id="libFilterMenu"><summary id="libFilterLabel">${tr('catalog.filters')}</summary><div id="libFilters">
    ${Object.entries(filters).map(([v,n])=>`<button data-lib="${v}">${n}</button>`).join('')}</div></details>
    <button class="gray" id="importExistingBtn">${tr('catalog.import')}</button></div><div id="appsList"></div></section>`)
  const menu=$('libFilterMenu'),label=$('libFilterLabel')
  const redraw=()=>{
    const chosen=rows.filter(g=>[g.name,caption(g)].some(s=>s.toLowerCase().includes(installedQuery.toLowerCase()))&&
      (installedFilter==='all'||{running:live(g),imported:imported(g),flat:g.flat===true,vr:g.flat===false}[installedFilter]))
    $('libSummary').textContent=`${tr('catalog.installed')} `+rows.length+(rows.some(live)?` ${tr('catalog.running')} `+rows.filter(live).length:'')+
      (rows.some(imported)?` ${tr('catalog.importedSuffix')} `+rows.filter(imported).length:'')+(chosen.length===rows.length?'':` ${tr('catalog.shown')} `+chosen.length)
    label.textContent=installedFilter==='all'?tr('catalog.filters'):filters[installedFilter]
    menu.querySelectorAll('button').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.lib===installedFilter)))
    const item=g=>`<div class="toolItem"><div class="fill"><b>${esc(caption(g))}</b>
      <p>${esc(displayLabel(g.source))} · ${live(g)?tr('app.runningBadge'):esc(runtimes[g.runtime]||g.runtime||tr('catalog.steamShortcut'))}</p></div>
      ${android?'':`<button class="gray" data-reclassify="${rows.indexOf(g)}">${software(g)?tr('catalog.moveToGames'):tr('catalog.moveToSoftware')}</button>`}
      ${g.path?`<button class="gray" data-directory="${esc(g.path)}">${tr('index.files')}</button>`:''}<button class="blue" data-app-index="${rows.indexOf(g)}">${android?tr('catalog.inGames'):tr('catalog.viewCard')}</button></div>`
    const section=(title,part)=>`<h3>${title} · ${part.length}</h3>`+(part.map(item).join('')||`<p>${tr('catalog.nothingHereYet')}</p>`)
    $('appsList').innerHTML=(android?chosen.map(item).join(''):chosen.length?
      section(tr('index.games'),chosen.filter(g=>!software(g)))+section(tr('catalog.software'),chosen.filter(software)):'')||
      `<div class="empty"><b>${rows.length?tr('catalog.noMatches'):android?tr('catalog.noAndroidAppsYet'):tr('catalog.noNonSteamGamesFound')}</b>
      <span>${rows.length?tr('catalog.changeYourSearchOrFilters'):tr('catalog.installAnAppOrAddGame')}</span>
      ${android?`<button class="blue" data-tool="appStore">${tr('catalog.openCatalog')}</button>`:`<button class="blue" data-page="installer">${tr('index.installGame')}</button>`}</div>`
  }
  $('libQ').oninput=e=>{installedQuery=e.target.value;redraw()}
  $('importExistingBtn').onclick=async()=>{
    if(await dialog(tr('catalog.importApps'),tr('catalog.importInfo'),tr('catalog.scanAgain')))renderTool(toolPage)
  }
  $('appsList').onclick=async e=>{
    const switcher=e.target.closest('[data-reclassify]')
    if(switcher){
      switcher.disabled=true
      const g=rows[+switcher.dataset.reclassify]
      try{
        const res=await call('layout',{entry:appIdentity(g),software:!software(g)})
        if(ctx.live()){layout.software=res.software;redraw()}
      }catch(error){switcher.disabled=false;report(error)}
      return
    }
    const b=e.target.closest('[data-app-index]')
    if(b){const g=rows[+b.dataset.appIndex];gameFilters.delete('installed');go('games');$('gameSource').value='';$('gameFilter').value=g.name;drawLibrary()}
  }
  const close=e=>{if(!menu.contains(e.target))menu.open=false}
  ctx.listen(document,'pointerdown',close)
  ctx.listen(document,'focusin',close)
  menu.ontoggle=()=>{if(menu.open)$('libFilters').scrollIntoView({block:'nearest'})}
  menu.onkeydown=e=>{if(e.key==='Escape'){e.preventDefault();e.stopPropagation();menu.open=false;label.focus()}}
  menu.onclick=e=>{
    const b=e.target.closest('[data-lib]')
    if(!b)return
    installedFilter=b.dataset.lib;menu.open=false;label.focus();redraw()
  }
  redraw()
}
async function androidDisplay(ctx){
  const apps=await toolRequest('androidDisplay')
  if(!ctx.live())return
  ctx.html(`<section class="panel"><h2>${tr('catalog.androidDisplaySettings')}</h2><p>${tr('catalog.launchALeptonAppOnThe')}</p>
    <div class="toolLine"><select id="andApp">${apps.map(a=>`<option>${esc(a)}</option>`).join('')||`<option value="">${tr('catalog.noRunningApps')}</option>`}</select>
    <button class="gray" data-tool="androidSettings">${tr('index.refresh')}</button></div><div id="dpiForm" ${apps.length?'':'hidden'}>
    <div class="toolLine"><label>${tr('catalog.width')}<input id="andW" type="number" value="1920"></label>
    <label>${tr('catalog.height')}<input id="andH" type="number" value="1080"></label><label>${tr('catalog.textScalingDpi')}<input id="andDpi" type="number" value="240"></label></div>
    <div class="toolLine"><button class="blue" id="applyDpi">${tr('controls.apply')}</button><button class="gray" id="resetDpi">${tr('controls.default')}</button>
    <button class="gray" id="addSplits">${tr('catalog.installAdditionalApksAndObbFiles')}</button></div><p id="dpiState"></p></div></section>`)
  const refresh=async opts=>{
    const response=await toolRequest('androidDisplay',{app:$('andApp').value,...opts})
    if(ctx.live())$('dpiState').textContent=response.join(' · ').replace(/Physical size/g,tr('catalog.resolution')).replace(/Override size/g,tr('catalog.installed')).replace(/Physical density/g,tr('catalog.density')).replace(/Override density/g,tr('catalog.selected'))
  }
  $('applyDpi').onclick=()=>refresh({width:$('andW').value,height:$('andH').value,dpi:$('andDpi').value}).catch(report)
  $('resetDpi').onclick=()=>refresh({reset:true}).catch(report)
  $('andApp').onchange=()=>refresh().catch(report)
  $('addSplits').onclick=async()=>{
    const title=await dialog(tr('catalog.androidData'),`${tr('catalog.enterTheGameFolderNameIn')} ~/${tr('catalog.devkitGameAdditionalApkAndObb')}`,tr('index.install'),true,true)
    if(title)toolRequest('androidFiles',{app:$('andApp').value,title}).then(()=>notify(tr('catalog.dataInstalled'))).catch(report)
  }
  if(apps.length)refresh().catch(report)
}
