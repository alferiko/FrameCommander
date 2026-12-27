'use strict'
const systemActions=[
  ['steamLink','game','Steam Link',tr('controls.openAppOnPc')],
  ['rdp','pc',tr('controls.remoteDesktop'),tr('controls.openRdpClientOnPc')],
  ['desktop','pc',tr('controls.desktopMode'),tr('controls.switchToKdePlasma')],
  ['game','game',tr('controls.returnToGamingMode'),tr('controls.restartSteamosSession')],
  ['steamvr','refresh',tr('controls.restartVr'),tr('controls.restartVrHint')],
  ['suspend','power',tr('controls.sleep'),tr('controls.pressTheHeadsetButtonToWake')],
  ['reboot','refresh',tr('controls.restart'),tr('controls.restartSteamFrame')],
  ['poweroff','power',tr('controls.shutDown'),tr('controls.powerOffSteamFrame')]
]
function toolCards(entries,attr){
  return '<div class="toolCards">'+entries.map(([key,symbol,title,detail])=>
    '<button data-'+attr+'="'+key+'">'+icon(symbol)+'<span><b>'+esc(title)+'</b><small>'+esc(detail)+'</small></span>'+icon('right')+'</button>').join('')+'</div>'
}
$('controlTools').innerHTML=toolsByGroup.map(([group,items])=>'<h2>'+esc(group)+'</h2>'+toolCards(items,'tool')).join('')
$('controlSystem').innerHTML=toolCards(systemActions,'power')
let controllerSeq=0, settingsSeq=0, settingsModel=null, mode='settings', applying=false
let headsetInfo={}
function resetControls(){
  disposeTools()
  paintPhone({active:false})
  controllerSeq++
  settingsSeq++
  settingsModel=null
  headsetInfo={}
  $('controllers').replaceChildren()
  $('controlList').replaceChildren()
  $('controlInfo').replaceChildren()
  $('settingsCount').textContent=''
}
function paintControllers(list){
  const sides={left:tr('controls.leftController'),right:tr('controls.rightController')}
  const devices=[...new Map(list.map(c=>[c.index??c,c])).values()]
  // A role assigned by SteamVR wins over hints and model-name guesses.
  // Keep the remaining devices visible without guessing their hand.
  const priority={role:3,hint:2,model:1}
  const known=[], other=[]
  for(const side of ['left','right']){
    const matches=devices.filter(c=>c.side===side)
    const rank=c=>priority[c.sideSource]??3
    const best=matches.filter(c=>!matches.some(d=>rank(d)>rank(c)))
    if(best.length===1)known.push(best[0])
  }
  for(const c of devices)if(!known.includes(c))other.push(c)
  const rows=other.length?[...known,...other]:['left','right'].map(side=>known.find(c=>c.side===side)||{side})
  $('controllers').innerHTML=rows.map(c=>{
    const level=Number.isFinite(c.capacity)?c.capacity:null
    const extra=other.indexOf(c)
    const name=extra<0?sides[c.side]:tr('controls.controller')+(other.length>1?' '+(extra+1):'')
    return '<div class="handBattery" title="'+(level==null?tr('controls.steamvrIsNotReportingBatteryLevel'):tr('controls.steamvrData'))+'">'+
      icon(c.charging?'charging':'battery')+'<span>'+name+'</span><b class="'+(level==null?'muted':level<20?'low':'')+'">'+
      (level==null?'—':level+' %')+'</b></div>'
  }).join('')+`<button class="text-btn" data-mode="settings">${tr('controls.headsetSettings')} `+icon('right')+'</button>'
}
function paintHardware(result){
  headsetInfo=result.headset?{...result.headset,sampledAt:Date.now()}:{}
  paintControllers(result.controllers||[])
  if(active==='home')paintDeviceInfo()
}
async function updateControllers(){
  if(!online) return
  const seq=++controllerSeq
  if(!$('controllers').children.length)paintControllers([])
  try{
    const result=await call('controllers')
    if(online && seq===controllerSeq)paintHardware(result)
  }catch{if(online && seq===controllerSeq)paintHardware({})}
}
let phoneTimer,phoneBusy=false
function paintPhone(state){
  clearTimeout(phoneTimer)
  const panel=$('phonePanel')
  panel.hidden=!state.active
  $('phoneButton').querySelector('span').textContent=state.active?tr('controls.disconnectPhone'):tr('index.phoneAccess')
  $('phoneButton').className=state.active?'blue':'gray'
  panel.replaceChildren()
  if(!state.active)return
  const remaining=Math.floor(state.seconds/60)+` ${tr('app.min')} `+state.seconds%60+` ${tr('controls.s')}`
  panel.innerHTML=state.peer?`<b>${tr('controls.phone')} `+esc(state.peer)+` ${tr('controls.connected')}</b> ${tr('controls.screenAndInputAccessRemaining')} `+remaining:
    `<b>${tr('controls.openOnYourPhone')} `+esc(state.url)+`</b><p>${tr('controls.checkTheTemporaryCertificateSSha')}</p><code>`+
    esc(state.fingerprint.match(/../g).join(' '))+`</code><p>${tr('controls.oneTimeCode')} <strong>`+esc(state.code)+'</strong> · '+remaining+'</p>'
  phoneTimer=setTimeout(()=>managePhone('state').catch(report),state.peer?5000:2000)
}
async function managePhone(action){
  if(phoneBusy)return
  if(!online)throw new Error(tr('controls.connectYourHeadset'))
  phoneBusy=true
  $('phoneButton').disabled=true
  try{
    const state=await call('phone',{action})
    if(online)paintPhone(state)
  }catch(e){
    if(online && !$('phonePanel').hidden)phoneTimer=setTimeout(()=>managePhone('state').catch(report),4000)
    throw e
  }finally{phoneBusy=false;$('phoneButton').disabled=false}
}
$('phoneButton').onclick=async()=>{
  if(!online){notify(tr('controls.connectYourHeadsetFirst'));return}
  if(!$('phonePanel').hidden)return managePhone('stop').catch(report)
  if(await dialog(tr('controls.phoneControl'),`${tr('controls.enableOnlyOnTrustedWiFi')}<p>${tr('controls.theCodeExpiresInTwoMinutes')}</p>`,tr('app.enable')))
    managePhone('start').catch(report)
}
setInterval(()=>{if((active==='home'||active==='stats') && online && !document.hidden) updateControllers()},15000)
document.addEventListener('visibilitychange',()=>{if(!document.hidden && online && (active==='home'||active==='stats'))updateControllers()})
function showControls(next=mode){return go('control:'+next)}
async function renderControls(next){
  mode=next
  for(const node of all('#controlTabs button'))node.classList.toggle('selected',node.dataset.mode===mode)
  $('controlSettings').hidden=mode!=='settings'
  $('settingsRefresh').hidden=mode!=='settings'
  $('controlTools').hidden=mode!=='tools'
  $('controlSystem').hidden=mode!=='system'
  $('control').scrollTop=mode==='tools'?directoryPosition:0
  if(mode==='settings') await readSettings()
}
async function readSettings(){
  const cur=++settingsSeq
  $('settingsRefresh').disabled=true
  if(!online){
    $('controlList').innerHTML=empty(tr('controls.connectSteamFrameToReadSettings'),true,'settings')
    return
  }
  if(!settingsModel)$('controlList').innerHTML=empty(tr('controls.readingSteamosAndSteamvrSettings'),false,'settings')
  try{
    const result=await call('controls',{op:'read'})
    if(!online || cur!==settingsSeq)return
    for(const item of result.items){
      item.group=displayLabel(item.group)
      item.label=displayLabel(item.label)
    }
    settingsModel=result
    paintHardware(result)
    const select=$('settingsGroup'), old=select.value
    const names=[...new Set(result.items.map(i=>i.group))]
    select.replaceChildren(new Option(tr('index.allCategories'),''),...names.map(n=>new Option(n,n)))
    if(names.includes(old))select.value=old
    $('controlInfo').innerHTML=(result.info||[]).map(([k,v])=>'<span>'+esc(displayLabel(k))+' · '+esc(displayLabel(v))+'</span>').join('')+
      (result.vrError?`<span>${tr('controls.steamvrIsCurrentlyUnavailable')}</span>`:'')
    drawSettings()
    return result
  }catch(e){
    if(cur===settingsSeq){settingsModel=null;$('controlList').innerHTML=empty(e.message,false,'settings')}
  }finally{if(cur===settingsSeq)$('settingsRefresh').disabled=false}
}
const settingNames={
  game:tr('controls.gamingMode'),desktop:tr('community.desktop'),balanced:tr('controls.balanced'),performance:tr('index.performance'),
  powersave:tr('controls.powerSaver'),'power-saver':tr('controls.powerSaver'),auto:tr('index.automatic'),manual:tr('community.manual'),
  low:tr('controls.low'),high:tr('controls.high'),normal:tr('controls.normal'),default:tr('controls.default'),schedutil:tr('controls.basedOnCpuLoad'),
  enabled:tr('controls.enabled'),disabled:tr('controls.disabled'),on:tr('controls.enabled'),off:tr('controls.off')
}
function drawSettings(){
  if(!settingsModel)return
  const text=$('settingsSearch').value.toLowerCase().trim(),group=$('settingsGroup').value
  const rows=settingsModel.items.filter(i=>(!group||i.group===group)&&[i.key,i.label,i.group].join(' ').toLowerCase().includes(text))
  $('settingsCount').textContent=`${tr('app.showing')} `+rows.length+` ${tr('app.of')} `+settingsModel.items.length
  const groups=[tr('controls.audio'),tr('controls.display'),'SteamOS',tr('controls.network'),'SteamVR',tr('controls.dashboardAndTheater'),tr('controls.standby'),tr('controls.surroundings')]
  $('controlList').innerHTML=groups.map(name=>{
    const items=rows.filter(i=>i.group===name)
    if(!items.length)return ''
    return '<h2>'+name+'</h2>'+items.map(item=>{
      const id=settingsModel.items.indexOf(item)
      const field=item.options?'<select>'+item.options.map(v=>'<option value="'+esc(v)+'" '+(v===item.value?'selected':'')+'>'+esc(settingNames[String(v).toLowerCase()]||v)+'</option>').join('')+'</select>':
        typeof item.value==='boolean'?'<label class="check"><input type="checkbox" '+(item.value?'checked':'')+'><span>'+(item.value?tr('controls.on'):tr('controls.offShort'))+'</span></label>':
          '<input type="number" required min="'+item.min+'" max="'+item.max+'" step="'+item.step+'" value="'+item.value+'" title="'+item.min+' – '+item.max+'">'
      return '<div class="settingRow" data-setting="'+id+'"><div>'+esc(item.label)+'<small>'+esc(item.key)+'</small></div><div class="field">'+field+'</div>'+
        '<button class="blue" data-apply="'+id+`" disabled>${tr('controls.apply')}</button>`+(item.reset?'<button class="sq" data-reset="'+id+`" title="${tr('controls.steamvrDefault')}">`+icon('refresh')+'</button>':'<i></i>')+'</div>'
    }).join('')
  }).join('') || empty(tr('controls.noMatchingSettings'),false,'settings')
  for(const node of all('.settingRow')){
    const field=node.querySelector('input,select'), item=settingsModel.items[node.dataset.setting]
    field.setAttribute('aria-label',item.label)
    field.oninput=()=>{
      if(field.type==='checkbox')node.querySelector('.check span').textContent=field.checked?tr('controls.on'):tr('controls.offShort')
      node.querySelector('[data-apply]').disabled=applying || !field.checkValidity() || settingValue(field)===item.value
    }
  }
}
function settingValue(field){
  return field.type==='checkbox'?field.checked:field.type==='number'?field.valueAsNumber:field.value
}
$('settingsRefresh').onclick=readSettings
$('settingsSearch').oninput=drawSettings
$('settingsGroup').onchange=drawSettings
$('controlList').addEventListener('click',async e=>{
  const button=e.target.closest('button')
  if(!button || !button.closest('.settingRow') || applying || !online)return
  const node=button.closest('.settingRow'),item=settingsModel.items[node.dataset.setting]
  const reset=button.dataset.reset!==undefined, field=node.querySelector('input,select')
  const value=settingValue(field)
  if(!reset&&!field.reportValidity())return
  const key=item.key
  if((reset||['bluetooth','wifi-power-management-state','gpu-performance-level','cpu-scaling-governor','cpu-scheduler','manual-gpu-clock','default-login-mode'].includes(key)) &&
      !await dialog(item.label,reset?tr('controls.restoreSteamvrDefault'):
        tr('controls.applyValue')+esc(String(value))+tr('controls.thisChangeMayAffectHeadsetOperation'),reset?tr('controls.reset'):tr('controls.apply')))return
  if(!online || !node.isConnected)return
  applying=true
  $('controlSettings').inert=true
  button.textContent='…'
  try{
    await call('controls',{op:reset?'reset':'write',key,value})
    const state=await readSettings()
    const checked=state?.items.find(i=>i.key===key)
    const equal=checked&&(checked.value===value || (typeof value==='number' && Math.abs(checked.value-value)<0.001))
    if(!checked || (!reset && !equal))notify(tr('controls.steamosDidNotConfirmTheNew'),true)
    else notify(item.label+' · '+(typeof checked.value==='boolean'?(checked.value?tr('controls.enabled'):tr('controls.off')):checked.value))
  }catch(e){report(e);drawSettings()}
  finally{applying=false;$('controlSettings').inert=false}
})
let powerPending=false
async function powerAction(action){
  if(action==='steamLink')return call('steamLink')
  if(!online){go('home');notify(tr('controls.connectYourHeadset'));return}
  if(action==='rdp')return call('rdp')
  if(powerPending||busy||running||launching||quitting)throw new Error(tr('controls.waitForHeadsetOperationsToFinish'))
  const title=systemActions.find(v=>v[0]===action)?.[2]
  if(!title)return
  const device=getDevice(), vr=action==='steamvr'
  const auth=!vr&&!['desktop','game'].includes(action), saved=auth && device.canUsePassword
  const body=`<p>${tr('index.headset')} `+esc(getDevice().host)+`${tr('controls.saveYourWorkAndFinishTransfers')}</p>`+
    (auth?saved?tr('controls.theSavedSteamosPasswordWillBe'):`<label>${tr('controls.steamosPassword')}<input type="password" id="powerSecret" autocomplete="off"></label>`:'')
  const accepted=await dialog(title,vr?esc(tr('controls.restartVrWarning')):body,vr?title:tr('app.continue'),false,true)
  const field=$('powerSecret'), password=field?.value||''
  if(field)field.value=''
  if(!accepted||!online||getDevice()!==device)return
  if(powerPending||busy||running||launching||quitting)throw new Error(tr('controls.waitForHeadsetOperationsToFinish'))
  if(auth&&!saved&&!password)throw new Error(tr('controls.enterYourSteamosPassword'))
  powerPending=true
  all('[data-power]').forEach(button=>button.disabled=true)
  homeLauncher.update()
  try{
    if(vr)notify(tr('controls.restartingVr'))
    await call('power',{action,password,saved,confirmed:true})
    notify(vr?tr('controls.vrRestarted'):tr('controls.commandSent')+' '+title+'.')
    if(vr&&online&&active==='home')updateControllers()
  }finally{
    powerPending=false
    all('[data-power]').forEach(button=>button.disabled=false)
    homeLauncher.update()
  }
}
document.addEventListener('keydown',e=>{
  if(e.code==='KeyT'&&!e.repeat&&!e.ctrlKey&&!e.altKey&&!e.metaKey&&!$('dialog').open&&!$('copyProgress').open&&
    !e.target.closest('input,textarea,select,[contenteditable]')&&online){e.preventDefault();openTool('pad')}
})
function hasFiles(e){return e.dataTransfer?.types.includes('Files')}
document.addEventListener('dragover',e=>{
  if(!hasFiles(e))return
  e.preventDefault()
  e.dataTransfer.dropEffect=busy||inspecting||$('dialog').open?'none':'copy'
  $('dropTarget').hidden=e.dataTransfer.dropEffect==='none'
})
document.addEventListener('dragleave',e=>{if(!e.relatedTarget)$('dropTarget').hidden=true})
document.addEventListener('drop',e=>{
  e.preventDefault()
  $('dropTarget').hidden=true
  if(!busy&&!inspecting&&!$('dialog').open&&e.dataTransfer.files.length){
    if(!bridge?.postMessageWithAdditionalObjects)return notify(tr('linux.drop'))
    bridge.postMessageWithAdditionalObjects({op:'drop'},[...e.dataTransfer.files])
  }
})
async function receiveDrop(paths){
  if(!paths.length||busy||inspecting||$('dialog').open)return
  const game=paths.length===1 && (active==='games'||active==='installer'||/\.(exe|zip|apk)$/i.test(paths[0]))
  const folder=panes.remote.ready?panes.remote.path:home
  const offer=paths.length===1 && (!online||game||active!=='files')
  if(offer){
    const answer=dialog(tr('controls.addGame'),esc(paths[0])+`<p>${tr('controls.checkFilesAndSelectTheRuntime')}</p>`,tr('index.installGame'))
    const box=$('dialog')
    if(online){
      const copy=document.createElement('button')
      copy.className='gray'
      copy.textContent=tr('controls.transferFiles')
      copy.onclick=()=>box.close('copy')
      box.querySelector('.dialogbar').prepend(copy)
    }
    if(await answer){go('installer');return inspect('drop',paths[0])}
    if(box.returnValue!=='copy')return
  }
  if(!online)throw new Error(tr('controls.connectYourHeadsetFirst'))
  if(await dialog(tr('controls.transferToHeadset'),esc(folder)+'<p>'+esc(paths.slice(0,6).join('\n'))+`</p>${tr('controls.totalItems')} `+paths.length,tr('controls.transfer')))
    await transfer('dropCopy',{paths,remotePath:folder})
}
