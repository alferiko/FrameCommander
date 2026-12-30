'use strict'
const $ = id => document.getElementById(id)
const all = selector => [...document.querySelectorAll(selector)]
const esc = value => String(value ?? '').replace(/[&<>"']/g, c =>
  ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'})[c])
const paths = {
  camera:'M3 6h4l2-3h6l2 3h4q1 0 1 1v12q0 1-1 1H3q-1 0-1-1V7q0-1 1-1zM16 13a4 4 0 1 1-8 0 4 4 0 1 1 8 0',
  star:'m12 2 3.1 6.4 7 .9-5.1 5 1.2 7-6.2-3.4-6.2 3.4 1.2-7-5.1-5 7-.9z',
  audio:'M3 9h4l5-4v14l-5-4H3zM16 8q4 4 0 8m3-11q7 7 0 14',
  grid:'M3 3h7v7H3zM14 3h7v7h-7zM3 14h7v7H3zM14 14h7v7h-7z',
  bell:'M4 17h16l-2-3V9a6 6 0 0 0-12 0v5z M10 20q2 2 4 0M12 2V1',
  down:'M5 9l7 7 7-7', right:'m9 5 7 7-7 7',
  min:'M4 17h16',max:'M5 5h14v14H5z', close:'M5 5l14 14M5 19 19 5',
  prev:'M20 12H4m7-7-7 7 7 7',next:'M4 12h16m-7-7 7 7-7 7',
  up:'M12 20V4m-7 7 7-7 7 7',home:'m2 11 10-9 10 9M5 10v11h5v-6h4v6h5V10',
  plus:'M4 12h16M12 4v16', plusbox:'M3 3h18v18H3z M7 12h10M12 7v10',
  search:'M18 10a7.5 7.5 0 1 1-15 0 7.5 7.5 0 0 1 15 0M16 16l5 5',
  wifi:'M2 8q10-9 20 0M5 12q7-7 14 0M8 16q4-4 8 0M11 20a1 1 0 1 0 2 0 1 1 0 1 0-2 0',
  battery:'M3 6h15q2 0 2 2v8q0 2-2 2H3q-2 0-2-2V8q0-2 2-2z M23 10v4M5 10v4m4-4v4',
  settings:'m9.5 2-.7 2.6-2 .9-2.6-.7L2 8.6l1.9 1.9v3L2 15.4l2.2 3.8 2.6-.7 2 .9.7 2.6h5l.7-2.6 2-.9 2.6.7 2.2-3.8-1.9-1.9v-3L22 8.6l-2.2-3.8-2.6.7-2-.9L14.5 2zM15.5 12a3.5 3.5 0 1 1-7 0 3.5 3.5 0 1 1 7 0',
  info:'M22 12a10 10 0 1 1-20 0 10 10 0 1 1 20 0M12 11v6M12 7v.2',
  eye:'M2 12Q12-3 22 12 12 27 2 12zM15 12a3 3 0 1 1-6 0 3 3 0 1 1 6 0',
  lock:'M5 10h14v11H5z M8 10V7a4 4 0 0 1 8 0v3M12 14v3',
  external:'M13 4h7v7M20 4l-10 10M10 5H4v15h15v-6',
  copy:'M9 8h11v13H9zM15 5V3H4v13h2',
  check:'M4 13l5 5L20 6',
  folder:'M2 5h8l2 3h10v12H2zM2 10h20', file:'M5 2h9l5 5v15H5zM14 2v6h5',
  windows:'M3 5l18-3v20L3 19zM3 12h18M11 4v16',
  android:'M2 17a10 10 0 0 1 20 0zM5 4l3 5M19 4l-3 5M8 13v.2m8-.2v.2',
  linux:'M4 5h16v14H4z M8 9l3 3-3 3m5 0h3',
  history:'M3 4v6h6M3 10a9 9 0 1 1 1 7M12 7v5l4 2',
  refresh:'M3 10a9 9 0 0 1 16-4l2 3m0-6v6h-6M21 14a9 9 0 0 1-16 4l-2-3m0 6v-6h6',
  download:'M4 18v3h16v-3M12 3v13m-5-5 5 5 5-5',
  trash:'M3 6h18M9 6V3h6v3m-10 0 1 15h12l1-15M10 10v7m4-7v7',
  plug:'M6 9h12v3a6 6 0 0 1-12 0zM9 3v6m6-6v6M12 18v4M4 9h16',
  power:'M12 2v10M6 5a9 9 0 1 0 12 0',
  play:'M6 3l14 9-14 9z',
  pc:'M2 4h20v13H2zM12 17v4M8 21h8', stats:'M2 13h4l4-9 4 16 4-9h4',
  addfolder:'M2 5h8l2 3h10v12H2zM9 14h6m-3-3v6',
  rename:'M14 5l5 5M3 21l5-1L21 7a2 2 0 0 0 0-3l-1-1a2 2 0 0 0-3 0L4 16z',
  game:'M7 6h10q4 0 5 12 0 4-6-2H8q-6 6-6 2Q3 6 7 6zM6 11h5M8.5 8.5v5M16 12h.2M18 10h.2',
}
function icon(name) {
  if(name==='vr') return '<i class="headset" aria-hidden="true"></i>'
  const shape = name==='charging'
    ? '<path d="M8 5H3a2 2 0 0 0-2 2v10a2 2 0 0 0 2 2h3m8 0h4a2 2 0 0 0 2-2V7a2 2 0 0 0-2-2h-2m7 5v4"/><path fill="currentColor" stroke="none" d="M14 1 5 13h5L8 23l9-13h-5z"/>'
    : '<path d="' + paths[name] + '"/>'
  return '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-linecap="round" stroke-linejoin="round" stroke-width="1.8" aria-hidden="true">' + shape + '</svg>'
}
all('[data-icon]').forEach(n => n.outerHTML = icon(n.dataset.icon))
const bridge = window.frameBridge ?? window.chrome?.webview
const linuxDesktop = !!window.frameBridge
// Backslashes are valid filename characters locally on Linux and on the headset.
function fileLeaf(path){
  return linuxDesktop||path.startsWith('/')?path.slice(path.lastIndexOf('/')+1):path.split(/[\\/]/).at(-1)
}
// Delayed replies from a previous document must not complete new requests after a language switch.
let seq = crypto.getRandomValues(new Uint32Array(1))[0] >>> 2
const waiting = new Map()
function call(op, args = {}) {
  return new Promise((resolve, reject) => {
    if (!bridge) return reject(new Error(tr('app.openTheFrameCommanderApp')))
    waiting.set(++seq, {resolve, reject})
    bridge.postMessage({id:seq, op, args})
  })
}
bridge?.addEventListener('message', ({data:m}) => {
  if (m.id) {
    const p = waiting.get(m.id)
    waiting.delete(m.id)
    if (p) m.error ? p.reject(Object.assign(new Error(m.error),{canceled:!!m.canceled})) : p.resolve(m.data)
    return
  }
  switch(m.type) {
    case 'linksChanged': scheduleLinkCheck();break
    case 'dropHover': $('dropTarget').hidden=!m.data||busy||inspecting||$('dialog').open; break
    case 'drop': $('dropTarget').hidden=true; receiveDrop(m.data).catch(report); break
    case 'notice': typeof m.data==='string'?notify(m.data):notify(m.data.text,false,m.data); break
    case 'sample': collect(m.data); break
    case 'gamePlayed':
      if(online){
        if(launching?.id===m.data.id)launching=null
        homeLauncher.played(m.data)
      }
      break
    case 'monitorError': monitorError = m.data; updateBattery(); notify(m.data, true); paintStats(); break
    case 'progress': progress(m.data); break
    case 'companionLink': showCompanionLink(m.data); break
    case 'mediaProgress': mediaProgress(m.data); break
    case 'copyProgress': showCopyProgress(m.data); break
    case 'speedProgress': speedTest.progress(m.data); break
    case 'moduleClose': confirmModuleClose(m.data).catch(report); break
    case 'moduleCloseEnd':
      if($('moduleClosePrompt')?.dataset.prompt===m.data.id && $('dialog').open)$('dialog').close('no')
      break
    case 'copyConflict': showConflict(m.data); break
    case 'output':
      if (online && m.data.run === commandId) appendOutput(m.data.chunk, m.data.error?'stderr':'stdout')
      break
    case 'lost': notify(m.data, true); if (!busy) disconnect().catch(report); break
  }
})
const logs = []
let toastTimer
function logEvent(text, error = false) {
  logs.unshift({time:new Date().toLocaleTimeString(uiLocale), text, error})
  logs.length = Math.min(150, logs.length)
}
const openMedia=(path,folder=false)=>call('openMedia',{path,folder}).catch(report)
function notify(text, error = false, media = null, action = null) {
  logEvent(text,error)
  $('toast').textContent = text
  $('toast').onclick=()=>{
    $('toast').hidden=true
    if(media)openMedia(media.path,media.folder)
    if(action)action.run()
  }
  if(media||action){
    const btn=document.createElement('button')
    btn.className='gray'
    btn.textContent=action?.label||(media.folder?tr('app.showInFolder'):tr('app.openOnPc'))
    $('toast').append(btn)
  }
  $('toast').className = error ? 'error' : ''
  $('toast').hidden = false
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => $('toast').hidden = true, media||action?10000:error?8500:4000)
}
const report = e => notify(e.message || String(e), true)
// Backdrop clicks target the dialog itself, just like clicks on its padding.
function onDismissibleBackdrop(e) {
  const box=$('dialog')
  if(e.target!==box || e.button!==0 || ($('aboutBanner').hidden&&!$('companionOffer')))return false
  const r=box.getBoundingClientRect()
  return e.clientX<r.left || e.clientX>=r.right || e.clientY<r.top || e.clientY>=r.bottom
}
let pressedBackdrop=false
$('dialog').addEventListener('pointerdown',e=>{pressedBackdrop=onDismissibleBackdrop(e)})
$('dialog').addEventListener('click',e=>{
  if(pressedBackdrop && onDismissibleBackdrop(e))$('dialog').close('no')
  pressedBackdrop=false
})

function dialog(title, html, ok = '', input = false, destructive = false, banner = false) {
  hideDescription()
  const box = $('dialog')
  if(box.open&&$('companionOffer'))box.close('no')
  // The browser queues the native close event. Finish a closed dialog before reusing its DOM.
  if(!box.open)box.onclose?.()
  if(banner && !$('aboutBanner').hasAttribute('src'))$('aboutBanner').src='about.png'
  $('aboutBanner').hidden=!banner
  box.querySelector('h1').textContent = title
  $('body').innerHTML = html + (input ? '<input id="response" maxlength="240" autocomplete="off">' : '')
  box.querySelector('.dialogbar').innerHTML = (ok ? '<button class="'+(destructive?'danger':'blue')+'" value="yes">'+esc(ok)+'</button>' : '') +
    '<button class="gray" value="no">' + (ok ? tr('index.cancelDialog') : tr('index.close')) + '</button>'
  box.querySelectorAll('button[value]').forEach(b => b.onclick = () => box.close(b.value))
  box.returnValue = 'no'
  box.showModal()
  box.scrollTop=0
  if(banner)box.focus({preventScroll:true})
  if(destructive) box.querySelector('[value=no]').focus({preventScroll:true})
  if($('body').querySelector('.modulePrompt'))$('body').scrollTop=0
  if (input) {
    $('response').focus()
    $('response').onkeydown = e => { if(e.key === 'Enter') box.close('yes') }
  }
  return new Promise(resolve => box.onclose = () => {
    if(box.open)return
    box.onclose=null
    resolve(box.returnValue === 'yes' && (input ? $('response').value : true))
  })
}

let profiles = [], online = false, connecting = false, busy = false, home = ''
let cable=null, routeChoice=null, linkTimer, linkCheck=0, refreshRoutes=null, disconnecting=false
let active = 'home', history = ['home'], position = 0, selectedProfile = 0
let pkg = null, inspecting = false, lastInfo = {}, monitorError = '', lastSample = 0
const tabs = {home:tr('index.headset'), files:tr('index.files'), stats:tr('app.metrics'), games:tr('index.games'), control:tr('index.controls'),installer:tr('index.installGames'), terminal:tr('index.console')}
const defaultDevice = {host:'frame',user:'steamos',port:22,keyPath:''}
const getDevice = () => profiles[selectedProfile] || defaultDevice
let monitorContext=''
function updateMonitorContext(){
  const graphs=active==='stats'&&!paused, hidden=document.hidden
  const key=graphs+'-'+hidden
  if(!bridge || key===monitorContext)return
  monitorContext=key
  call('monitorContext',{graphs,hidden}).catch(report)
}
document.addEventListener('visibilitychange',updateMonitorContext)
function go(route, push = true, directory = '', localDirectory = '') {
  if($('copyProgress').open)return
  hideDescription()
  hideFilePeek()
  if(route==='control')route='control:'+mode
  const [page,detail,subpage]=route.split(':')
  if(page==='tool'&&detail==='community'){
    if(subpage&&quickLinks.has(route)){
      Object.assign(moduleFilter,{mode:subpage,category:'',query:'',ai:''})
    }else moduleFilter.mode='all'
  }
  if(active==='games'&&page!=='games')leaveLibrary()
  if (active==='control' && mode==='tools')directoryPosition=$('control').scrollTop
  if (active==='tool' && page!=='tool') suspendTool()
  if (push && history[position] !== route) {
    history = [...history.slice(0,position+1), route]
    position++
  }
  active = page
  updateMonitorContext()
  highlightShortcut(route)
  $('prev').disabled = position === 0
  $('next').disabled = position === history.length-1
  const currentTab=page==='installer'?'games':page==='tool'?toolSection(detail):page
  all('nav [data-page],nav [data-tool]').forEach(b => {
    const selected=(b.dataset.page||b.dataset.tool)===currentTab&&b.id!=='network'
    b.classList.toggle('active',selected)
    if(selected)b.setAttribute('aria-current','page')
    else b.removeAttribute('aria-current')
  })
  $('tool').hidden=page!=='tool'
  for (const id of Object.keys(tabs)) $(id).hidden = page !== id
  if (page === 'files') {
    if (localDirectory || !panes.local.ready) loadPane('local',localDirectory)
    if (directory || !panes.remote.ready) loadPane('remote',directory)
  } else if(page==='stats'){
    if(online && (!headsetInfo.sampledAt || Date.now()-headsetInfo.sampledAt>15000))updateControllers()
    if(detail)$('sensorFilter').value=''
    chooseGroup(Object.hasOwn(categories,detail)?detail:'all')
  } else if(page==='home')paintStats()
  else if (page === 'games') openLibrary(detail)
  else if (page === 'control') renderControls(detail)
  else if (page === 'tool') renderTool(detail)
  else if (page === 'terminal' && online) sshTerminal.show()
  if(page==='home' && online){
    updateControllers()
    homeLauncher.enter()
  }
  if(page!=='games'&&launching)scheduleRunning()
  $('menu').hidden = true
}
function placePath(place){
  const paths={home:'Documents',downloads:'Downloads',games:'devkit-game',logs:'.local/share/Steam/logs'}
  return place==='pc'?'/':home.replace(/\/+$/,'')+'/'+paths[place]
}
function highlightShortcut(route) {
  if(route.startsWith('stats:')&&!shortcutIds.includes('page:'+route))route='stats'
  if(route.startsWith('tool:community:')&&!shortcutIds.includes(route))route='tool:community'
  const place=route==='files'&&panes.remote.ready&&all('#items [data-place]').find(b=>placePath(b.dataset.place)===panes.remote.path)
  for(const button of all('#items [data-page],#items [data-tool],#items [data-place]')){
    const selected=place?button===place:(button.dataset.page||'tool:'+button.dataset.tool)===route
    button.classList.toggle('selected',selected)
    if(selected)button.setAttribute('aria-current','page')
    else button.removeAttribute('aria-current')
  }
}
function sidebar() {
  const filter = $('sideFilter').value.toLowerCase()
  const group = (title, items) => {
    const rows = items.filter(x=>x[1].toLowerCase().includes(filter))
    return rows.length ? '<details open><summary>'+icon('down')+title+'</summary>' + rows.map(([img,name,action,suffix='']) =>
      '<button '+action+' title="'+esc(name)+'">'+icon(img)+'<span>'+esc(name)+'</span>'+suffix+'</button>').join('') + '</details>' : ''
  }
  const devices = profiles.length ? profiles : [defaultDevice]
  $('items').innerHTML = group(tr('app.devices')+devices.length+')',devices.map((p,i) =>
    ['vr', p.host === 'frame' ? 'Steam Frame' : 'Steam Frame · '+p.host, 'data-device="'+i+'" '+(i===selectedProfile?'class="selected"':''),
    '<i class="dot '+(online && i===selectedProfile?'on':'')+'"></i>'])) +
    group(tr('app.quickAccess'),shortcutIds.map(id=>quickLinks.get(id)))
  highlightShortcut(history[position])
}
function setProfile(index) {
  if (online || connecting) return
  routeChoice=null
  selectedProfile = index
  const p = getDevice()
  for (const k of ['host','port','user','keyPath']) $(k).value = p[k]
  $('auth').value = p.keyPath ? 'key' : 'password'
  auth()
  sync()
  go('home')
}
function matchingLogin() {
  const host = $('host').value.trim().toLowerCase()
  return profiles.find(p => p.host.toLowerCase() === host && p.port === Number($('port').value) && p.user === $('user').value.trim())
}
function auth() {
  const key = $('auth').value === 'key'
  const profile = matchingLogin()
  const device = key ? null : profile
  $('firstLogin').hidden = !!profile?.canRoute
  $('route').hidden = !profile?.canRoute
  $('directIp').value = ''
  const wifi=profile?.wifiHint
  $('directIp').placeholder = wifi ? tr('app.automatic')+' '+wifi : tr('index.automatic')
  $('routeStatus').className = ''
  $('routeStatus').textContent = wifi ? tr('app.lastWorkingIp')+' '+wifi :
    tr('app.theAppWillFindTheHeadset')
  $('byName').hidden = !profile?.addressHint
  const saved = !!device?.canUsePassword
  $('keyrow').hidden = !key
  $('secretTitle').textContent = key ? tr('app.keyPassphrase') : tr('index.password')
  $('secret').required = !key && !saved
  $('secret').placeholder = key ? tr('app.ifTheKeyIsEncrypted') : saved ? tr('app.enterANewPasswordToReplace') : tr('index.enterHeadsetPassword')
  $('secret').value = ''
  $('secret').type = 'password'
  $('remember').checked = saved
  $('autoLabel').hidden = !saved
  $('autoConnect').checked = matchingLogin()?.autoConnect ?? true
  $('rememberLabel').hidden = key || saved
  $('savedNote').hidden = !key && !device?.hasPassword
  $('savedText').textContent = key ? tr('app.keyPassphrasesAreNeverSaved') :
    saved ? tr('app.passwordSavedOnThisPc') : tr('app.passwordUnavailableOnThisPcEnter')
  $('forgetPassword').hidden = !device?.hasPassword
  $('eye').hidden = saved
}
async function setAuto(enabled) {
  const p = matchingLogin()
  if (!p?.canUsePassword || connecting) return
  $('autoConnect').disabled = true
  try {
    profiles = await call('setAutoConnect',{endpoint:p.endpoint, enabled})
    notify(enabled ? tr('app.connectOnStartupEnabled') : tr('app.automaticConnectionDisabled'))
  } finally {
    if (matchingLogin()?.endpoint === p.endpoint) $('autoConnect').checked = matchingLogin().autoConnect
    $('autoConnect').disabled = connecting
  }
}
function offlineMode(){
  if(routeChoice)return routeChoice.mode
  const p=matchingLogin()
  if($('directIp').value.trim())return 'wifi'
  if(p?.viaValve)return 'direct'
  if(cable?.peer && !p?.preferWifi && (p?.viaUsb||Number($('port').value)===22&&
     (p||$('host').value.trim()==='frame'||$('host').value.trim()===cable.peer)))return 'usb'
  return 'wifi'
}
function reflect() {
  const host=$('host').value || 'frame'
  const p=online?getDevice():matchingLogin()
  const mode=online?(p.viaUsb?'usb':p.viaValve?'direct':'wifi'):offlineMode()
  const address=(online?p.addressHint:mode==='usb'?cable?.peer:mode==='direct'?routeChoice?.peer||p?.addressHint:
    $('directIp').value.trim()||p?.wifiHint)||host
  const endpoint=(address.includes(':') && !address.startsWith('[')?'['+address+']':address)+':'+$('port').value
  $('link').textContent=endpoint
  $('link').title=address===host?endpoint:host+' · '+endpoint
  const label=mode==='usb'?'USB-C':mode==='direct'?tr('app.valveAdapter'):'Wi-Fi'
  $('linkLabel').textContent=label
  const button=$('switchLink')
  if(button.dataset.transport!==mode){
    button.dataset.transport=mode
    button.querySelector('svg').outerHTML=icon(mode==='usb'?'plug':'wifi')
  }
  $('usbBadge').hidden=!cable?.peer||mode==='usb'
  button.title=tr('index.switchConnection')+' · '+label+' · '+endpoint+($('usbBadge').hidden?'':' · '+tr('usb.ready'))
  button.setAttribute('aria-label',button.title)
  $('profile').textContent = $('user').value || 'steamos'
}
function sync() {
  sidebar()
  reflect()
  $('network').innerHTML = '<i class="dot '+(online?'on':'')+'"></i>'+(online?tr('app.connectedViaSsh'):connecting?tr('app.connecting'):tr('app.disconnected'))
  $('connect').innerHTML = icon(online?'power':'plug')+(online?tr('app.disconnect'):connecting?tr('app.connecting'):tr('index.connect'))
  $('connect').disabled = connecting || busy
  $('switchLink').disabled = connecting || busy
  $('connect').classList.toggle('alt',online)
  all('#login input,#login select,#login button,#route input,#route button').forEach(n => n.disabled = connecting)
  $('setup').hidden = online
  $('controllers').hidden = !online
  $('homeActions').hidden = !online
  if(online)homeLauncher.update()
  if(!online) {
    $('homeStorage').hidden = true
    $('storageVolumes').replaceChildren()
  }
  $('overview').hidden = !online
  updateBattery()
  $('install').disabled = !online || busy || !pkg || inspecting
  $('steamInstall').disabled = !online || busy
  all('[data-module-install],[data-module-remove],[data-module-upgrade],[data-module-repair-steam],#moduleScan').forEach(button=>button.disabled=busy||!online)
  all('[data-remove]').forEach(button=>button.disabled = busy || !online)
  if(active==='games')updateGameActions()
  $('gameHint').textContent = online ? tr('app.afterInstallationOpenLibraryNonSteam') : tr('app.connectYourSteamFrameToInstall')
  $('pause').disabled = !online
  $('terminalOffline').hidden = online
  $('shell').hidden = !online
  $('consoleModes').hidden = $('clearConsole').hidden = $('consoleHint').hidden = !online
  $('shellConnection').textContent = online ? getDevice().user+'@'+getDevice().host : ''
  if (!online) $('terminalOffline').innerHTML = empty(tr('app.connectYourHeadsetToRunCommands'),true,'linux')
  commandControls()
  updateCopy()
}
async function connect(automatic = false, byName = false) {
  if (online || connecting || !$('login').reportValidity()) return
  const keyPath = $('auth').value === 'key' ? $('keyPath').value : ''
  if (!keyPath && $('auth').value === 'key') throw new Error(tr('app.selectYourPrivateKeyFile'))
  const useSaved = !keyPath && !!matchingLogin()?.canUsePassword && !$('secret').value
  const directIp = !automatic && !byName && matchingLogin()?.canRoute ? $('directIp').value.trim() : ''
  const choice=!automatic&&!byName&&!directIp?routeChoice:null
  const routeMode=choice?.mode||(!automatic&&!byName&&!directIp&&!matchingLogin()&&offlineMode()==='usb'?'usb':'')
  const args = {host:$('host').value,port:Number($('port').value),user:$('user').value,keyPath,
    secret:$('secret').value,remember:!keyPath && $('remember').checked,useSaved,
    autoConnect:$('autoConnect').checked, automatic, directIp, byName,routeMode,adapterId:choice?.id}
  connecting = true
  $('routeStatus').className = ''
  $('routeStatus').textContent = directIp?`${tr('app.connectingToIp')} `+directIp:tr('app.checkingHeadsetAddress')
  sync()
  try {
    const pending = call('connect',args)
    args.secret = ''
    $('secret').value = ''
    $('secret').type = 'password'
    const result = await pending
    routeChoice=null
    profiles = result.profiles
    layout=result.layout
    home = result.home
    selectedProfile = 0
    online = true
    if(active!=='home')updateControllers()
    $('home').scrollTop = 0
    panes.remote.ready = false
    auth()
    const device = getDevice()
    notify((automatic?`${tr('app.autoConnect')} `:`${tr('app.sshAndSftpConnected')} `)+device.host+(device.addressHint?' · '+device.addressHint:''))
    go(history[position]||active,false)
    companionConnectionChanged()
  } catch(e) {
    $('routeStatus').className = 'error'
    $('routeStatus').textContent = e.message
    throw e
  } finally { connecting = false; sync() }
}
async function disconnect() {
  if (busy) throw new Error(tr('app.waitForTheTransferToFinish'))
  if (!online||disconnecting) return
  disconnecting=true
  try{await call('disconnect')}finally{disconnecting=false}
  mediaProgress(null)
  online = false
  companionConnectionChanged()
  resetControls()
  monitorError = ''
  samples.clear()
  layout={pins:null,software:{}}
  lastInfo = {}
  wifiSource = ''
  lastSample = 0
  sampleSeconds = 2
  paused = false
  $('pause').textContent = tr('index.pause')
  panes.remote = newPane()
  ++librarySequence
  resetCovers()
  library = []
  libraryWarnings = []
  gameFilters.clear()
  quitting=null
  launching=null
  activeGames=null
  homeLauncher.reset()
  $('library').replaceChildren()
  $('gameFilter').value = ''
  $('gameSource').replaceChildren(new Option(tr('index.allSources'),''))
  ++commandId
  running = false
  sshTerminal.reset()
  clearTerminal()
  home = ''
  sync()
  go('home')
}


// Metrics are [stable id, name, unit, value, group, source] tuples.
const samples = new Map()
let layout={pins:null,software:{}}
function canonicalPins(pins){
  const aliases=lastInfo.sensorAliases || {}
  return [...new Set(pins.map(id=>aliases[id]??id).filter(id=>!detailOnly.has(id)))]
}
function dashboardSensors(display){
  if(layout.pins)return canonicalPins(layout.pins).map(id=>display.get(id)).filter(Boolean)
  const all=[...samples.values()]
  const gpu=all.find(m=>m.id.startsWith('gpu.')&&available(m))||all.find(m=>m.kind==='clock'&&/gpu/i.test(m.label))
  return [samples.get('cpu'),gpu,samples.get('ram'),samples.get('temp.cpu.max')].filter(Boolean)
}
let pinPending=false
async function setDashboard(pins){
  if(pinPending||!online)return
  pinPending=true
  const previous=layout
  try{
    const updated=await call('layout',{pins})
    if(layout===previous)layout=updated
  }catch(e){report(e)}
  finally{pinPending=false;paintStats()}
}
$('graphs').addEventListener('change',e=>{
  if(!e.target.matches('[data-pin]'))return
  const pins=layout.pins?new Set(canonicalPins(layout.pins)):new Set(all('#graphs [data-pin]:checked').map(b=>b.dataset.pin))
  if(!layout.pins)for(const m of dashboardSensors(samples))pins.add(m.id)
  if(e.target.checked)pins.add(e.target.dataset.pin)
  else pins.delete(e.target.dataset.pin)
  setDashboard([...pins])
})
const lines = {load:'#3da8fb',temp:'#ffa963',wifi:'#50d9de',power:'#91cc65',clock:'#b998ff',memory:'#4ed8c2',io:'#78bbf4',system:'#8ac8ff'}
let group = 'all', paused = false, wifiSource='', sampleSeconds=2
const staleSample = () => Date.now()-lastSample > Math.max(8500,sampleSeconds*1000+5000)
function collect(packet,now=Date.now()) {
  lastInfo = {...packet.info,valve:packet.valve}
  sampleSeconds = packet.interval ?? 2
  lastSample = now
  monitorError = ''
  for(const id of Object.keys(lastInfo.sensorAliases || {}))samples.delete(id)
  for(const id of lastInfo.hiddenIio || [])samples.delete(id)
  const metrics=[...packet.metrics,...(packet.valve?.metrics || []),...opticalReadings(headsetInfo,now)]
  const peak=cpuTemperature(packet.metrics)
  if(peak)metrics.push(peak)
  for (const [id,raw,rawUnit,value,kind,source] of metrics) {
    if (!Number.isFinite(value)) continue
    const unit=displayLabel(rawUnit)
    const previous=samples.get(id)
    if (!previous || previous.raw!==raw || previous.source!==source || previous.unit!==unit || previous.kind!==kind) {
      // A hwmon mirror of the same battery or thermal channel can take over mid-graph.
      const aliases=lastInfo.sensorAliases||{}
      const continuous=previous && previous.unit===unit && previous.kind===kind &&
        (previous.raw===raw || aliases[source]===id || aliases[previous.source]===id)
      const [label,detail]=metricName(id,raw,unit,kind,source)
      samples.set(id,{id,raw,label,detail,unit,kind,source,values:continuous?previous.values:[]})
    }
    const metric=samples.get(id)
    // Keep the cadence of each point, including history collected while minimized.
    metric.values.push([now,value,sampleSeconds])
  }
  for(const [id,m] of samples) {
    while(m.values.length && now - m.values[0][0] > 900000) m.values.shift()
    if(!m.values.length) samples.delete(id)
  }
  updateBattery()
  samplePower()
  if (online) paintStats()
}
const available = m => m && m.values.at(-1)[0] === lastSample && !staleSample() && !monitorError
const reading = m => available(m) ? m.values.at(-1)[1] : null
const batteryStates = {
  charging:[tr('app.charging'),tr('app.thePowerSourceCanRunThe')],
  external:[tr('app.externalPower'),tr('app.externalPowerMeetsTheHeadsetS')],
  full:[tr('app.fullyCharged'),tr('app.theBatteryIsFullAndIs')],
  weak:[tr('app.lowPower'),tr('app.thePowerSupplyIsInsufficientThe')],
  discharging:[tr('index.battery'),tr('app.theBatteryIsDischarging')],
  unknown:[tr('index.battery'),tr('app.currentDirectionUnknown')]
}
const powered = state => ['charging','external','full'].includes(state)
const arcturusStates={
  connected:tr('app.cameraConnected'),partial:tr('app.cameraPartial'),unbound:tr('app.cameraUnbound'),
  absent:tr('app.cameraAbsent'),unknown:tr('app.cameraUnknown')
}
function updateArcturus(fresh) {
  const state=fresh && Object.hasOwn(arcturusStates,lastInfo.arcturus)?lastInfo.arcturus:'unknown'
  if($('arcturus').dataset.state===state)return
  $('arcturus').dataset.state=state
  $('arcturusStatus').textContent=arcturusStates[state]
  document.querySelector('.hardware').classList.toggle('withArcturus',state==='connected')
}
function updateBattery() {
  const fresh=online && lastSample && !staleSample() && !monitorError
  updateArcturus(fresh)
  const cell=fresh ? lastInfo.battery : null
  const state=cell?.state || 'unknown'
  const [caption,detail]=batteryStates[state] || batteryStates.unknown
  const fact=$('batteryFact')
  if(fact.dataset.state!==state) {
    fact.dataset.state=state
    fact.classList.toggle('powered',powered(state))
    $('batteryGlyph').innerHTML=icon(powered(state)?'charging':'battery')
  }
  $('batteryCaption').textContent=caption
  $('battery').textContent=cell?.capacity==null?'—':format(cell.capacity)+' %'
  fact.title=cell?detail:tr('app.noRecentBatteryData')
}
function timeStatus({source,raw,reason}) {
  const empty=source.includes('time_to_empty')
  const [label]=metricName(source,raw,tr('app.min'),'power',source)
  let title=tr('app.noEstimate'), detail=tr('app.theControllerHasNotEstimatedThe')
  if(reason==='charging'){
    title=tr('app.chargingStatus')
    detail=tr('app.theBatteryIsChargingTimeTo')
  } else if(reason==='full'){
    title=tr('app.batteryFull')
    detail=empty?tr('app.theBatteryIsNotDischargingTime'):tr('app.chargingComplete')
  } else if(reason==='external'){
    title=tr('app.externalPower')
    detail=empty?tr('app.externalPowerIsSufficientTheBattery'):tr('app.theBatteryLevelIsNotRising')
  } else if(reason==='weak' || reason==='discharging'){
    title=reason==='weak'?tr('app.lowPower'):tr('app.discharging')
    detail=reason==='weak'?batteryStates.weak[1]:tr('app.theBatteryIsDischargingTimeTo')
  }
  return {id:source,source,kind:'power',raw,label,detail,title,reason}
}
function statusCard(m,footer=''){
  return '<div class="chart time-status" title="'+esc(m.raw+'\n'+m.source)+'"><header>'+esc(m.label)+'</header>'+
    '<div class="time-state '+(powered(m.reason)?'powered':m.reason==='weak'?'weak':'')+'">'+
    icon(powered(m.reason)?'charging':'battery')+esc(m.title)+'</div><p>'+esc(m.detail)+'</p>'+footer+'</div>'
}
function measurementText(value,unit,digits=2,showUnit=true){
  const milli=unit===tr('metrics.a')?tr('metrics.ma'):unit===tr('metrics.w')?tr('metrics.mw'):null
  if(milli && Math.abs(value)<1)return format(value*1000,3)+' '+milli
  return format(value,digits)+(showUnit&&unit?' '+unit:'')
}
function chart(m,sec,footer='') {
  const value=reading(m)
  const state=indicator(m,value)
  const detail=m.detail
  const title=[m.label,detail,m.raw,m.source]
  const header='<header>'+esc(m.label)+'</header><p>'+esc(detail)+'</p>'
  const attrs=' data-metric="'+esc(m.id)+'" style="--line:'+lines[m.kind]+'" title="'+esc(title.join('\n'))+'"'
  if(state!==null){
    const warning=['fan.alarm','battery.protection','battery.health','usb.checks'].includes(m.id)&&value>0
    return '<div class="chart statusMetric"'+attrs+'>'+header+'<strong class="'+(warning?'alert':'')+'">'+
      (value==null?'—':esc(state))+'</strong>'+footer+'</div>'
  }
  const range = sec * 1000
  const data = m.values.filter(([t])=>lastSample-t <= range)
  const ys = data.map(x=>x[1])
  const low = Math.min(...ys), high = Math.max(...ys)
  const db=m.unit===tr('app.dbm')||m.unit===tr('app.db')
  const min = db ? low-4 : m.unit==='%' ? 0 : Math.min(0,low)
  const electrical=m.unit===tr('metrics.a')||m.unit===tr('metrics.w')
  const max = m.id.startsWith('cooling.') ? Number(m.raw) : db ? high+4 : m.unit==='%' ? 100 : Math.max(electrical?0.001:1,high*1.1)
  const points = data.map(([t,v])=>[(280*(1-(lastSample-t)/range)).toFixed(1), (70-68*(v-min)/(max-min)).toFixed(1)])
  let d='', area=''
  points.forEach(([x,y],i)=>{
    if (!i || data[i][0]-data[i-1][0]>Math.max(5500,(data[i-1][2]??2)*1000+3500)) {
      if (i) area += ' L'+points[i-1][0]+',70Z'
      d += 'M'+x+','+y
      area += 'M'+x+',70L'+x+','+y
    } else {
      d += 'L'+x+','+y
      area += 'L'+x+','+y
    }
  })
  const end = points.at(-1)
  if (end) area+='L'+end[0]+',70Z'
  return '<div class="chart"'+attrs+' data-end="'+lastSample+'" data-range="'+range+'">'+header+'<strong>'+
    (value==null?'—':esc(sensorText(m,value)))+'</strong>'+
    '<svg viewBox="0 0 280 72" preserveAspectRatio="none">'+
    '<path d="M0 2H280M0 25H280M0 48H280M0 70H280M70 2V70M140 2V70M210 2V70" stroke="#ffffff13"/>'+
    '<path d="'+area+'" fill="var(--line)" opacity=".16"/><path d="'+d+'" stroke="var(--line)" stroke-width="1.7" fill="none" vector-effect="non-scaling-stroke"/>'+
    (end?'<circle cx="'+end[0]+'" cy="'+end[1]+'" r="2.3" fill="var(--line)"/>':'')+
    '<line y1="0" y2="72" stroke="white" opacity="0"/></svg><small>'+(ys.length?`<span>${tr('app.minimum')} `+esc(sensorText(m,low,2,electrical))+`</span><span>${tr('app.max')} `+esc(sensorText(m,high,2,electrical))+'</span>':tr('app.noReadings'))+'</small>'+footer+'</div>'
}
document.addEventListener('pointermove', e => {
  const graph = e.target.closest('.chart:not(.time-status) svg')
  const panel = graph?.closest('.chart')
  for (const old of all('.chart.reading')) {
    if (panel === old) continue
    old.classList.remove('reading')
    old.querySelector('line').setAttribute('opacity',0)
    old.querySelector('small').innerHTML = old.dataset.limits
  }
  if (!graph) return
  const metric = samples.get(panel.dataset.metric)
  if(!metric) return
  const rect = graph.getBoundingClientRect()
  const x = Math.min(1,Math.max(0,(e.clientX-rect.left)/rect.width))
  const at = Number(panel.dataset.end) - (1-x)*Number(panel.dataset.range)
  const point = metric.values.reduce((prev,cur) => Math.abs(cur[0]-at)<Math.abs(prev[0]-at) ? cur : prev)
  const line = graph.querySelector('line')
  line.setAttribute('x1',x*280)
  line.setAttribute('x2',x*280)
  line.setAttribute('opacity',.65)
  const foot = panel.querySelector('small')
  if(!panel.classList.contains('reading')) panel.dataset.limits = foot.innerHTML
  panel.classList.add('reading')
  const near = point[0]<=Number(panel.dataset.end) && Math.abs(point[0]-at)<Math.max(1600,(point[2]??2)*500+600)
  foot.textContent = new Date(near?point[0]:at).toLocaleTimeString(uiLocale)+' · '+(near?sensorText(metric,point[1],3):tr('app.noSample'))
})
function empty(text, connect = false, glyph = 'stats') {
  return '<div class="empty">'+icon(glyph)+esc(text)+(connect?`<button class="blue" data-page="home">${tr('app.goToConnection')}</button>`:'')+'</div>'
}
function storageHealth(){
  if(!online)return ''
  return storageIds.map(id=>{
    const m=samples.get(id),value=reading(m)
    const text=storageText(id,value)
    if(!text)return ''
    const alert=id==='ufs.eol'?value>1:id==='ufs.critical'?value>0:value===11
    return '<span class="ufsEntry" title="'+esc(m.detail)+'"><span>'+esc(m.label)+'</span>'+
      '<b'+(alert?' class="ufsAlert"':'')+'>'+esc(text)+'</b></span>'
  }).join('')
}
function paintStorageHealth(){
  const target=$('storageUfs')
  if(!target)return
  const html=storageHealth()
  target.hidden=!html
  if(target.dataset.content!==html)target.innerHTML=target.dataset.content=html
}
function paintStorage(){
  const disks=(lastInfo.storage||[]).filter(d=>Number.isFinite(d.total)&&d.total>0&&Number.isFinite(d.free)&&d.free>=0&&d.free<=d.total)
  const health=storageHealth()
  $('homeStorage').hidden=!disks.length&&!health
  $('storageVolumes').innerHTML=disks.map(d=>
    '<span class="volume"><span>'+esc(d.path)+'</span><b>'+size(d.free)+` ${tr('app.freeOf')} `+size(d.total)+'</b>'+
    '<progress aria-hidden="true" max="'+d.total+'" value="'+(d.total-d.free)+'"></progress></span>').join('')+
    (health?'<span class="ufsHealth">'+health+'</span>':'')
}
function paintPanels(panels){
  const pair=[panels?.[0]||{},panels?.[1]||{}]
  const lines=[]
  function add(name,value){
    const vals=pair.map(value)
    if(vals.every(v=>v==null))return
    const cells=vals.map(v=>{
      if(v==null)return '<td>—</td>'
      if(typeof v!=='object')return '<td>'+esc(v)+'</td>'
      const raw=v.codes.map(n=>'0x'+n.toString(16).toUpperCase().padStart(2,'0')).join(' ')
      return '<td title="'+raw+'">'+esc(v.text)+'</td>'
    })
    lines.push('<tr><th scope="row">'+esc(name)+'</th>'+cells.join('')+'</tr>')
  }
  function factory(codes,asText=false){
    if(!codes?.length||!codes.every(Number.isInteger))return null
    const ascii=asText&&codes.every(n=>n>=33&&n<=126)?String.fromCharCode(...codes):''
    return {codes,text:/^[A-Za-z0-9_-]+$/.test(ascii)?ascii:codes.join(' / ')}
  }
  add(tr('app.manufacturer'),p=>p.vendor)
  for(const hz of [90,120])add('VCOM · '+hz+' '+tr('app.hz'),p=>p['vcom'+hz])
  const primary=lines.length
  add(tr('panel.model'),p=>factory([p.mdlbasecode1,p.mdlbasecode2,p.mdlbasecode3],true))
  add(tr('panel.suffix'),p=>factory(p.markingSuffix,true))
  for(const key of ['gamma','contrast','brightnessdataw32','brightnessdataw255','supplierid','drivericproductcode'])
    add(tr('panel.'+key),p=>factory([p[key]]))
  for(const key of ['white','red','green','blue']){
    const prefix='colorpointof'+key
    add(tr('panel.'+key)+' X / Y',p=>factory([p[prefix+'x'],p[prefix+'y']]))
  }
  const calibration=lines.length>primary
  if(calibration)lines.splice(primary,0,'<tr><th colspan="3">'+esc(tr('panel.codes'))+'</th></tr>')
  const html=(lines.length?'<table><thead><tr><th></th><th scope="col">'+esc(tr('panel.left'))+'</th><th scope="col">'+esc(tr('panel.right'))+'</th></tr></thead><tbody>'+lines.join('')+'</tbody></table>':'')+
    (calibration?'':'<p>'+esc(tr('panel.noCalibration'))+'</p>')
  const node=$('panelTable')
  if(node.dataset.content!==html)node.innerHTML=node.dataset.content=html
}
function paintDeviceInfo(){
  const info=lastInfo, hmd=headsetInfo, wifi=info.wifi||{}
  const join=(...items)=>[...new Set(items.filter(Boolean))].join(' · ')
  const rows=pairs=>pairs.filter(([,v])=>v!==undefined&&v!==null&&v!=='').map(([k,v,hint])=>
    '<div'+(hint?' title="'+esc(hint)+'"':'')+'><span>'+esc(k)+'</span><b>'+esc(v)+'</b></div>').join('')
  const minutes=Math.floor((info.uptime||0)/60)
  const memory=key=>info[key]===0?tr('app.deviceDisconnected'):info[key]?join(size(info[key]),
    info[key+'Available']!=null?size(info[key+'Available'])+` ${tr('app.available')}`:''):''
  const selection=window.getSelection()
  if(!selection.isCollapsed && $('details').contains(selection.anchorNode))return
  $('deviceRows').innerHTML=rows([
    [tr('app.model'),hmd.model||info.model||'Steam Frame'],[tr('app.manufacturer'),hmd.manufacturer||info.vendor],
    [tr('app.serialNumber'),info.serial||hmd.serial||(lastSample?tr('app.unavailable'):tr('app.loading'))],
    [tr('app.steamvrSerialNumber'),info.serial&&hmd.serial!==info.serial?hmd.serial:''],
    [tr('app.headsetRevision'),hmd.revision],[tr('app.trackingFirmware'),hmd.firmware],
    [tr('app.trackingSystem'),hmd.tracking]
  ])
  paintPanels(info.panels)
  $('displayRows').innerHTML=rows([
    [tr('app.resolutionPerEye'),info.displayPerEye],
    [tr('sensor.optical.ipd'),Number.isFinite(hmd.ipdMm)?format(hmd.ipdMm,2)+' '+tr('metrics.mm'):''],
    [tr('sensor.optical.vsync'),Number.isFinite(hmd.vsyncToPhotonsMs)?format(hmd.vsyncToPhotonsMs,3)+' '+tr('speed.ms'):''],
    [tr('app.displayRefreshRate'),Number.isFinite(hmd.hz)&&hmd.hz>0?hmd.hz+` ${tr('app.hz')}`:'']
  ])
  $('systemRows').innerHTML=rows([
    [tr('app.deviceName'),info.host],[tr('app.os'),join(info.os,info.version&&!info.os?.includes(info.version)?info.version:'')],
    [tr('app.build'),join(info.build,info.variant)],[tr('app.activeSteamosSlot'),info.slot],[tr('app.kernel'),info.kernel],[tr('app.architecture'),info.arch],
    [tr('app.uptime'),info.uptime!=null?join(minutes>=1440&&Math.floor(minutes/1440)+` ${tr('app.d')}`,
       Math.floor(minutes/60)%24+` ${tr('app.h')} `+minutes%60+` ${tr('app.min')}`):''],
    [tr('app.sshAddress'),getDevice().addressHint||getDevice().host],[tr('index.username'),getDevice().user],
    ['Wi-Fi',join(wifi.name,wifi.signal&&wifi.signal+' %',wifi.frequency?.replace('MHz',tr('app.mhz')))]
  ])
  const wear=reading(samples.get('battery.wear'))
  const wearHint=wear===0?tr('sensor.status.wearFloor'):tr('sensor.battery.wear.hint')
  $('hardwareRows').innerHTML=rows([
    [tr('panel.boardRevision'),info.boardRevision],
    [tr('app.board'),info.board!==info.soc?info.board:''],
    ['BIOS',join(info.bios,info.biosDate)],[tr('app.systemOnChip'),join(info.soc,info.socId&&'ID '+info.socId)],
    [tr('app.chipRevision'),info.socRevision],[tr('app.chipSerialNumber'),info.socSerial],
    [tr('app.processor'),info.cpu],[tr('app.cpuCores'),info.cores||''],[tr('app.graphicsProcessor'),info.gpu],
    [tr('app.usableRam'),memory('ram')],[tr('app.swap'),memory('swap')],
    [tr('sensor.battery.wear'),wear==null?'':'≈ '+format(wear,2)+' %',wearHint+'\n'+tr('sensor.status.wearFormula')]
  ])
}
function wifiChannels(display) {
  const radios=lastInfo.radios||[]
  const valve=lastInfo.valve
  const thermal=m=>m.kind==='temp'&&wifiThermal(m.raw)
  const sources=radios.map(r=>({
    id:'hmd.'+r.dev, name:r.ap?tr('app.directLink'):tr('app.headsetNetwork'),
    detail:[r.dev,r.channel?`${tr('app.channel')} `+r.channel:'',r.frequency?r.frequency+` ${tr('app.mhz')}`:''].filter(Boolean).join(' · ')
  }))
  if(!sources.length&&[...display.values()].some(thermal))
    sources.push({id:'hmd',name:tr('app.headsetRadio'),detail:tr('app.temperature')})
  if(valve?.present){
    const freq=reading(display.get('wifi.valve.frequency'))
    sources.push({id:'valve',name:tr('app.valveAdapter'),detail:!valve.online?tr('app.disconnected'):freq?`${tr('app.pc')} `+freq+` ${tr('app.mhz')}`:tr('app.connectedToPc')})
  }
  if(!sources.some(item=>item.id===wifiSource))wifiSource=sources[0]?.id||''
  const buttons=$('wifiSources')
  const html=sources.map(s=>'<button data-radio="'+esc(s.id)+'" aria-pressed="'+(s.id===wifiSource)+'">'+icon('wifi')+
    '<span><b>'+esc(s.name)+'</b><small>'+esc(s.detail)+'</small></span></button>').join('')
  if(buttons.dataset.content!==html){
    const focused=document.activeElement?.dataset.radio
    buttons.innerHTML=buttons.dataset.content=html
    if(focused)all('#wifiSources button').find(b=>b.dataset.radio===focused)?.focus({preventScroll:true})
  }
  const pc=wifiSource==='valve'
  const prefix='wifi.'+wifiSource+'.'
  const note=$('wifiNote')
  note.textContent=pc?tr('app.theWindowsDriverDoesNotReport'):
    wifiSource.startsWith('hmd.')&&!available(display.get(prefix+'noise'))?
      tr('app.noiseDataIsUnavailableForThis'):''
  note.hidden=!note.textContent
  return m=>{
    if(m.kind==='wifi')return m.id.slice(0,m.id.lastIndexOf('.')+1)===prefix
    if(pc)return false
    if(thermal(m)||m.id==='cooling.wifi')return true
    return m.id.startsWith('net.')&&'hmd.'+m.id.slice(4,m.id.lastIndexOf('.'))===wifiSource
  }
}
const wifiOrderKeys=['quality','signal','noise','snr','busy','bssLoad','temp','average','ack','beacon',
  ...Array.from({length:8},(_,i)=>'chain'+(i+1)),'rx','tx','rxMcs','txMcs','rxNss','txNss','rate','io','retry','failed','fcs','frequency','width']
function wifiOrder(m) {
  return wifiOrderKeys.indexOf(m.kind==='wifi'?m.id.split('.').at(-1):m.kind)
}
function paintStats() {
  if(active==='tool'&&toolPage==='storage'){
    paintStorageHealth()
    return
  }
  const display=new Map(samples)
  for(const id of detailOnly)display.delete(id)
  for(const note of lastInfo.timeNotes || []) display.set(note.source,timeStatus(note))
  const pinned=dashboardSensors(display)
  const duration = Number($('duration').value)
  const status = !online ? tr('app.connectSteamFrameToViewSensor') :
    monitorError || (!lastSample ? tr('app.waitingForTheFirstSample') : staleSample() ? tr('app.readingsAreStaleCheckYourConnection') : '')
  if (active === 'home' && online) {
    $('quickCharts').innerHTML = status ? empty(status) : pinned.map(m=>m.reason?statusCard(m):chart(m,60)).join('') ||
      `<div class="empty">${tr('app.chooseSensorsUnderMetrics')}<button class="blue" data-page="stats">${tr('index.allSensors')}</button></div>`
    paintStorage()
    paintDeviceInfo()
    return
  }
  if(active !== 'stats' || paused || pinPending || $('graphs').querySelector('.pinSensor:active')) return
  const search = $('sensorFilter').value.toLowerCase().trim()
  $('wifiPanel').hidden=group!=='wifi'||!!status
  const inGroup=group==='wifi'&&!status?wifiChannels(display):m=>group==='all'||group===m.kind||(group==='iio'&&m.id.startsWith('iio.'))
  const metrics = [...display.values()].filter(m=>inGroup(m) && [m.label,m.detail,m.raw,m.source,m.title,categories[m.kind]].join(' ').toLowerCase().includes(search))
  const order = group==='wifi'?wifiOrder:m => m.id === 'cpu'? -3 : m.id.startsWith('gpu.')? -2 : m.id==='ram'? -1 : Object.keys(categories).indexOf(m.kind)
  metrics.sort((a,b)=>order(a)-order(b) || a.label.localeCompare(b.label,uiLocale,{numeric:true}))
  $('meta').textContent = status ? '' : `${tr('app.channels')} `+metrics.filter(m=>m.reason || available(m)).length+` ${tr('app.of')} `+metrics.length+`   ${tr('app.updatedAt')} `+
    new Date(lastSample).toLocaleTimeString(uiLocale)+`   ${tr('app.monitorInterval').replace('{0}',sampleSeconds)}`
  const selected=new Set(pinned.map(m=>m.id))
  const focus=document.activeElement?.dataset.pin
  $('graphs').innerHTML = status ? empty(status,!online) : metrics.map(m=>{
    const pin='<label class="pinSensor"><input type="checkbox" data-pin="'+esc(m.id)+'" '+(selected.has(m.id)?'checked':'')+`>${tr('app.showOnHomeScreen')}</label>`
    return m.reason?statusCard(m,pin):chart(m,duration,pin)
  }).join('') || empty(group==='wifi'&&!search?tr('app.noWiFiReadingsForThis'):tr('app.noMatchingSensors'))
  if(focus)all('#graphs [data-pin]').find(b=>b.dataset.pin===focus)?.focus({preventScroll:true})
}
function chooseGroup(next) {
  group = next
  $('groups').innerHTML = Object.entries(categories).map(([id,name]) =>
    '<button data-group="'+id+'" class="'+(id===group?'active':'')+'">'+name+'</button>').join('')
  paintStats()
}
setInterval(()=>{
  if(online && lastSample && staleSample()) {
    updateBattery()
    paintStats()
  }
}, 3000)

function newPane(){return {path:'',parent:'',rows:[],selected:new Set(),sort:'name',reverse:false,anchor:0,version:0,ready:false}}
const panes = {local:newPane(),remote:newPane()}
$('panes').innerHTML = Object.keys(panes).map(side =>
  '<div class="pane" data-side="'+side+'"><div class="pane-header">'+icon(side==='local'?'pc':'vr')+(side==='local'?tr('app.computer'):'Steam Frame')+
  '<div class="search">'+icon('search')+'<input type="search" id="'+side+`Filter" placeholder="${tr('index.search')}"></div></div>`+
  `<div class="bar"><button class="sq" data-file="up" title="${tr('app.upOneLevel')}">`+icon('up')+'</button>'+
  '<button class="sq" data-file="home" title="'+(side==='local'?tr('app.documents'):tr('app.headsetHomeFolder'))+'">'+icon('home')+'</button>'+
  '<input id="'+side+`Path" spellcheck="false" aria-label="${tr('app.path')}">`+
  `<button class="sq" data-file="refresh" title="${tr('index.refresh')}">`+icon('refresh')+'</button>'+
  `<button class="sq" data-file="mkdir" title="${tr('app.newFolder')}">`+icon('addfolder')+'</button>'+
  '<button class="sq" id="'+side+`Rename" data-file="rename" title="${tr('app.renameF2')}" aria-label="${tr('app.renameFileOrFolder')}" disabled>`+icon('rename')+'</button>'+
  (side==='remote'?'<button class="sq" id="remoteAccess" data-file="access" title="'+tr('files.access')+' (Alt+Enter)" aria-label="'+tr('files.access')+'" disabled>'+icon('lock')+'</button>':'')+
  '<button class="sq" id="'+side+`Delete" data-file="delete" title="${tr('app.deleteDeleteKey')}" aria-label="${tr('app.deleteSelectedFilesAndFolders')}" disabled>`+icon('trash')+'</button></div>'+
  `<div class="thead"><button data-sort="name">${tr('app.name')}</button><button data-sort="size">${tr('app.size')}</button><button data-sort="modified">${tr('app.modified')}</button></div>`+
  '<div class="list" id="'+side+'List" tabindex="0"></div><div class="pane-foot" id="'+side+'Foot"></div></div>').join('')
function updateCopy() {
  for (const side of Object.keys(panes)) {
    const p = panes[side], n = p.selected.size
    const blocked=busy || !p.ready || !n || p.path==='::' || side==='remote'&&!online ||
      p.visible.some(r=>p.selected.has(r.name)&&r.link)
    $(side+'Delete').disabled=blocked
    $(side+'Rename').disabled=blocked||n!==1
    if(side==='remote')$('remoteAccess').disabled=blocked||n!==1
    $(side+'Foot').textContent = n ? `${tr('app.selected')} `+n : `${tr('app.items')} `+(p.visible?.length || 0)
    document.querySelector('[data-copy="'+(side==='local'?'up':'down')+'"]').disabled =
      !online || busy || !n || !panes.local.ready || !panes.remote.ready || panes.local.path==='::'
  }
}
let peekSeq=0,peekTimer
function hideFilePeek(){
  ++peekSeq
  clearTimeout(peekTimer)
  $('filePeek').hidden=true
  $('filePeek').querySelector('img').removeAttribute('src')
}
$('panes').addEventListener('pointerover',e=>{
  const row=e.target.closest('.frow')
  if(!row||row.contains(e.relatedTarget))return
  hideFilePeek()
  const side=row.closest('.pane').dataset.side,p=panes[side],file=p.visible[+row.dataset.index]
  if(!file||file.dir||file.link||file.size>32*1024*1024||!/\.(?:png|jpe?g|jfif|gif|bmp|tiff?|webp|ico|avif)$/i.test(file.name))return
  row.removeAttribute('title')
  const seq=peekSeq
  peekTimer=setTimeout(async()=>{
    try{
      const data=await call('imagePreview',{local:side==='local',path:p.path,name:file.name})
      if(seq!==peekSeq)return
      const peek=$('filePeek'),img=peek.querySelector('img')
      img.src=data
      await img.decode()
      if(seq!==peekSeq||!row.isConnected||active!=='files')return
      peek.querySelector('span').textContent=file.name+' · '+size(file.size)
      peek.hidden=false
      const bounds=row.closest('.pane').getBoundingClientRect()
      const left=side==='remote'?bounds.left-peek.offsetWidth-12:bounds.right+12
      peek.style.left=Math.max(8,Math.min(innerWidth-peek.offsetWidth-8,left))+'px'
      peek.style.top=Math.max(8,Math.min(row.getBoundingClientRect().top-50,innerHeight-peek.offsetHeight-12))+'px'
    }catch{if(seq===peekSeq)hideFilePeek()}
  },320)
})
$('panes').addEventListener('pointerout',e=>{
  const row=e.target.closest('.frow')
  if(row&&!row.contains(e.relatedTarget))hideFilePeek()
})
$('panes').addEventListener('scroll',hideFilePeek,true)
window.addEventListener('blur',hideFilePeek)
window.addEventListener('resize',hideFilePeek)
function drawPane(side) {
  hideFilePeek()
  const p = panes[side]
  const filter = $(side+'Filter').value.toLowerCase()
  const collator = new Intl.Collator(uiLocale,{numeric:true,sensitivity:'base'})
  p.visible = p.rows.filter(r=>($('hidden').checked || !r.name.startsWith('.')) && r.name.toLowerCase().includes(filter))
  p.visible.sort((a,b)=> Number(b.dir)-Number(a.dir) || (p.reverse?-1:1)*
    (p.sort === 'size' ? a.size-b.size : collator.compare(a[p.sort],b[p.sort])))
  $(side+'List').innerHTML = p.visible.map((r,i)=>
    '<div draggable="'+(!r.link&&p.path!=='::')+'" class="frow '+(r.dir?'dir ':'')+(p.selected.has(r.name)?'sel ':'')+(r.link?'blocked':'')+'" data-index="'+i+'" title="'+esc(r.link?tr('app.linkOrSpecialFile'):r.name)+'">'+
    '<span>'+icon(r.dir?'folder':r.link?'external':'file')+'<em>'+esc(r.name)+'</em></span><span>'+(r.dir?'—':size(r.size))+'</span><span>'+
    (r.modified?new Date(r.modified).toLocaleDateString(uiLocale):'')+'</span></div>').join('') || empty(tr('app.folderIsEmptyOrNoMatches'),false,'folder')
  updateCopy()
}
async function loadPane(side, path = '') {
  hideFilePeek()
  const p = panes[side]
  const version = ++p.version
  const list = $(side+'List')
  p.ready = false
  p.selected.clear()
  p.visible = []
  p.rows = []
  p.anchor = 0
  updateCopy()
  if(side === 'remote' && !online) {
    $(side+'Path').value = ''
    list.innerHTML = empty(tr('app.connectTheHeadsetToAccessFiles'),true,'vr')
    return
  }
  list.innerHTML = empty(tr('app.openingFolder'),false,'folder')
  try {
    const res = await call('list',{local:side==='local',path})
    if(version!==p.version || panes[side]!==p) return
    if (p.path!==res.path) $(side+'Filter').value=''
    Object.assign(p,res,{ready:true})
    if(side==='remote'&&active==='files')highlightShortcut('files')
    $(side+'Path').value = p.path
    list.scrollTop=0
    drawPane(side)
  } catch(e) {
    if(version===p.version) {
      list.innerHTML = empty(e.message,false,'folder')
      $(side+'Path').value = p.path
    }
  }
}
function selectRow(side, i, ctrl, shift) {
  const p=panes[side]
  const row=p.visible[i]
  if (!row || row.link) return
  $(side+'List').focus({preventScroll:true})
  if(!ctrl) p.selected.clear()
  if(shift) {
    for(const r of p.visible.slice(Math.min(i,p.anchor), Math.max(i,p.anchor)+1)) if(!r.link) p.selected.add(r.name)
  } else {
    if(ctrl && p.selected.has(row.name)) p.selected.delete(row.name)
    else p.selected.add(row.name)
    p.anchor=i
  }
  for (const el of $(side+'List').querySelectorAll('[data-index]')) {
    el.classList.toggle('sel',p.selected.has(p.visible[el.dataset.index].name))
  }
  updateCopy()
}
function paneChild(side,row) {
  const path=panes[side].path
  if(path==='::')return row.name
  return side==='local' && !path.startsWith('/')?path.replace(/\\$/,'')+'\\'+row.name:path.replace(/\/$/,'')+'/'+row.name
}
function openDir(side,row) {
  if(row?.dir&&!row.link)loadPane(side,paneChild(side,row))
}
async function fileAction(side,action) {
  const p=panes[side]
  if(side==='remote'&&!online) return
  if(action==='access'&&side==='remote')return editRemoteAccess()
  if(action==='home') return loadPane(side,side==='local'?'::documents':'')
  if(action==='up') return loadPane(side,p.parent)
  if(action==='delete'||action==='rename'){
    const rename=action==='rename',local=side==='local'
    if($(side+(rename?'Rename':'Delete')).disabled||$('dialog').open||busy)return
    const files=p.visible.filter(r=>p.selected.has(r.name)), version=p.version
    if(!files.length||files.some(r=>r.link)||rename&&files.length!==1)return
    const first=files[0],recursive=files.some(r=>r.dir)
    const device=local?tr('app.onThisPC'):tr('app.theHeadset')
    let name
    hideFilePeek()
    if(rename){
      const answer=dialog(`${tr('app.rename')} `+(first.dir?tr('app.folder'):tr('app.file'))+` ${tr('app.on')} `+device,esc(p.path),tr('app.rename'),true)
      const input=$('response'),dot=first.name.lastIndexOf('.')
      input.maxLength=255
      input.value=first.name
      input.setAttribute('aria-label',tr('app.newName'))
      input.setSelectionRange(0,!first.dir&&dot>0?dot:first.name.length)
      name=await answer
      if(name===false||name===first.name)return
      if(!name.trim())throw new Error(tr('app.enterANewName'))
    }else{
      const what=files.length===1?(first.dir?tr('app.folder'):tr('app.file')):recursive?tr('app.selectedItems'):tr('app.files')
      if(!await dialog(`${tr('app.delete')} `+what+(local?` ${tr('app.fromThisPc')}`:` ${tr('app.fromTheHeadset')}`),
        '<b>'+esc(p.path)+'</b><div class="deletion">'+files.map(f=>'<div>'+esc(f.name)+(f.dir?` ${tr('app.folderSuffix')}`:'')+'</div>').join('')+
        '</div>'+(recursive?`${tr('app.foldersAndAllTheirContentsIncluding')}\n`:
          `${tr('app.totalSize')} `+size(files.reduce((s,f)=>s+f.size,0))+'.\n')+tr('app.deletedItemsCannotBeRecoveredFrom'),
        tr('app.delete'),false,true))return
    }
    if(busy||p!==panes[side]||version!==p.version||active!=='files')return
    busy=true
    sync()
    let renamed=false
    try{
      if(rename){
        await call('renameFile',{local,path:p.path,file:first,name})
        renamed=true
        notify(`${tr('app.newNameOn')} `+device+' — '+tr('app.openQuote')+name+tr('app.closeQuote')+'.')
      }else{
        const {deleted,errors}=await call('deleteFiles',{local,path:p.path,files,recursive})
        if(errors.length)await dialog(`${tr('app.itemsDeleted')} `+deleted,`${tr('app.couldNotFinishDeleting')}\n`+esc(errors.join('\n')))
        else notify(`${tr('app.itemsDeleted')} `+deleted)
      }
    }finally{
      busy=false
      sync()
      if(p===panes[side]&&version===p.version){
        if(renamed&&!name.toLowerCase().includes($(side+'Filter').value.toLowerCase()))$(side+'Filter').value=''
        await loadPane(side,p.path)
        if(renamed&&p.ready&&p.version===version+1){
          const index=p.visible.findIndex(row=>row.name===name)
          if(index>=0){
            selectRow(side,index,false,false)
            $(side+'List').querySelector('.sel')?.scrollIntoView({block:'nearest'})
          }
        }
      }
    }
    return
  }
  if(action==='mkdir') {
    if(!p.ready || p.path==='::' || busy) return
    const name=await dialog(tr('app.newFolder'),esc(p.path),tr('app.create'),true)
    if(!name) return
    await call('mkdir',{local:side==='local',path:p.path,name})
  }
  await loadPane(side,p.path)
}
for (const side of Object.keys(panes)) {
  $(side+'Filter').oninput = ()=> {
    const p=panes[side]
    if (p.ready) {p.selected.clear();drawPane(side)}
  }
  $(side+'Path').onkeydown = e=>{if(e.key==='Enter') loadPane(side,e.target.value)}
  $(side+'List').ondblclick = e=>openDir(side,panes[side].visible[e.target.closest('[data-index]')?.dataset.index])
  $(side+'List').onkeydown = e=>{
    const p=panes[side]
    if(!p.ready) return
    if(e.ctrlKey && e.code==='KeyA') {
      e.preventDefault()
      p.selected=new Set(p.visible.filter(x=>!x.link).map(x=>x.name))
      drawPane(side)
    }
    if(e.key==='Backspace') loadPane(side,p.parent)
    if((e.key==='Delete'||e.key==='F2')&&!e.repeat){
      e.preventDefault()
      fileAction(side,e.key==='F2'?'rename':'delete').catch(report)
    }
    if(side==='remote'&&e.key==='Enter'&&e.altKey){
      e.preventDefault()
      if(!e.repeat)fileAction(side,'access').catch(report)
      return
    }
    if(e.key==='Enter' && p.selected.size===1) openDir(side,p.visible.find(x=>p.selected.has(x.name)))
  }
}
$('hidden').onchange = ()=>Object.keys(panes).forEach(side=>{
  if(panes[side].ready) {panes[side].selected.clear();drawPane(side)}
})
function showConflict({id,conflict}) {
  if(!$('copyProgress').open||$('abortCopy').disabled)return
  clearTimeout(copyIdleTimer)
  const box=$('copyConflict'),allFiles=$('conflictAll')
  const {source,target,upload,incoming,existing,canReplace}=conflict
  hideFilePeek()
  hideDescription()
  $('conflictHeading').textContent=canReplace?tr('index.fileAlreadyExists'):tr('app.nameAlreadyInUse')
  $('conflictName').textContent=incoming.name
  function describe(row,path,local,heading){
    const type=row.link?tr('app.linkOrDevice'):row.dir?tr('app.folderTitle'):size(row.size)
    const date=row.modified?new Date(row.modified).toLocaleString(uiLocale):''
    return '<div><b>'+icon(local?'pc':'vr')+heading+(local?tr('app.computer'):'Steam Frame')+'</b>'+
      '<strong>'+esc(type)+'</strong><small>'+esc(date)+'</small><span>'+esc(path)+'</span></div>'
  }
  $('conflictRows').innerHTML=describe(incoming,source,upload,`${tr('app.source')} `)+describe(existing,target,!upload,`${tr('app.destination')} `)
  $('conflictHint').textContent=canReplace
    ? tr('app.replacingDeletesThePreviousVersionKeeping')
    : tr('app.foldersLinksAndItemsOfA')
  allFiles.checked=false
  allFiles.closest('label').hidden=!canReplace
  box.querySelector('[value=replace]').disabled=!canReplace
  box.returnValue='cancel'
  box.onclose=()=>{
    box.onclose=null
    if(box.returnValue==='cancel')markCopyStopping()
    else watchCopyIdle()
    call('copyAnswer',{id,choice:box.returnValue,all:canReplace&&allFiles.checked}).catch(report)
  }
  box.showModal()
  box.querySelector('[value=skip]').focus({preventScroll:true})
}
$('copyConflict').onclick=e=>{
  const button=e.target.closest('button[value]')
  if(button&&!button.disabled)$('copyConflict').close(button.value)
}
function transferSummary(result) {
  const totals=[`${tr('app.filesTransferred')} `+result.copied]
  if(result.replaced)totals.push(`${tr('app.replaced')} `+result.replaced)
  if(result.skipped)totals.push(`${tr('app.skipped')} `+result.skipped)
  if(result.created)totals.push(`${tr('app.foldersCreated')} `+result.created)
  if(result.merged)totals.push(`${tr('app.foldersMerged')} `+result.merged)
  return [totals.join(' · '),...result.examples].join('\n')
}
// Both the gallery and automatic sync can run while a foreground task owns the footer.
let foregroundTransfer=null, mediaTransfer=null, mediaTimer
function renderTransfers() {
  const p=foregroundTransfer||mediaTransfer
  const bar=$('progress'), label=$('downloads').querySelector('span')
  const preparing=p?.stage==='prepare'||p?.stage==='export'
  const percent=p?.total?Math.min(100,100*p.done/p.total):0
  const position=p?.count>1?p.index+'/'+p.count+' · ':''
  const detail=preparing?tr(p.stage==='export'?'tools.mediaExport':'tools.mediaPreparing')+' ':
    p?.total&&!p.registering?Math.floor(percent)+' % · '+size(p.done)+' / '+size(p.total)+' · ':''
  label.textContent=p?position+detail+p.current:tr('index.transfers')
  label.title=p?label.textContent:''
  bar.classList.toggle('indeterminate',preparing)
  bar.style.width=(preparing?100:percent)+'%'
  bar.hidden=!preparing&&!p?.total
  if(preparing||!p?.total)bar.removeAttribute('aria-valuenow')
  else bar.setAttribute('aria-valuenow',Math.floor(percent))
}
function mediaProgress(p) {
  clearTimeout(mediaTimer)
  if(p?.stage==='idle'){
    // Keep successful short transfers visible for one beat.
    if(mediaTransfer?.total && mediaTransfer.done===mediaTransfer.total && mediaTransfer.index===mediaTransfer.count){
      mediaTimer=setTimeout(()=>mediaProgress(null),800)
      return
    }
    p=null
  }
  mediaTransfer=p
  if(!foregroundTransfer)renderTransfers()
}
function transferStatus(current) {
  foregroundTransfer=current?{current}:null
  renderTransfers()
}
function progress(p) {
  foregroundTransfer={...p,current:fileLeaf(p.current)}
  renderTransfers()
  $('cancel').hidden = !!p.registering
}
async function transfer(op,args) {
  if (busy) return
  busy=true
  sync()
  const copying=op==='copy'||op==='dropCopy'
  if(!copying)transferStatus(tr('app.preparingFiles'))
  $('cancel').hidden=copying
  try {
    if(copying)beginCopy(op==='dropCopy'||args.upload,args)
    const result = await call(op,args)
    notify(copying?transferSummary(result):tr('app.steamConfirmedRegistrationOf')+args.name+tr('app.closeQuote')+'.\n'+result)
  } catch(error) {
    if(!copying||!error.canceled)throw error
    notify(tr('files.interrupted'))
  } finally {
    if($('copyConflict').open){$('copyConflict').onclose=null;$('copyConflict').close()}
    if(copying){
      clearTimeout(copyIdleTimer)
      if($('copyProgress').open)$('copyProgress').close()
    }
    busy=false
    $('cancel').hidden=true
    transferStatus(null)
    sync()
    if (active==='games') refreshLibrary()
    for(const side of Object.keys(panes)) {
      if(active==='files') loadPane(side,panes[side].path)
      else panes[side].ready = false
    }
  }
}


let commandId=0, running=false, commandHistory=[], cursor=0, draft='', outputLength=0
function appendOutput(text, kind) {
  const box=$('output')
  const follow=box.scrollHeight - box.clientHeight - box.scrollTop < 35
  const line=document.createElement('span')
  line.className=kind
  line.textContent=text
  box.append(line)
  outputLength+=text.length
  while (box.childElementCount>1800 || outputLength>512*1024) {
    outputLength-=box.firstChild.textContent.length
    box.firstChild.remove()
  }
  if(follow) box.scrollTop=box.scrollHeight
}
function clearTerminal(){
  $('output').replaceChildren()
  outputLength=0
  commandHistory=[]
  cursor=0
  draft=$('command').value=''
  if(!running) $('commandStatus').textContent=''
}
function commandControls(){
  if(online)homeLauncher.update()
  $('command').disabled=!online || running
  $('stopCommand').hidden=!running
  $('stopCommand').disabled=false
  $('runCommand').hidden=running
  $('runCommand').disabled=!online || !$('command').value.trim()
}
async function runCommand(){
  const field=$('command'), command=field.value
  if(!online || running || !command.trim()) return
  const run=++commandId
  running=true
  if(commandHistory.at(-1)!==command) commandHistory.push(command)
  if(commandHistory.length>100) commandHistory.shift()
  cursor=commandHistory.length
  draft=field.value=''
  commandControls()
  $('commandStatus').textContent=tr('app.running')
  appendOutput('$ '+command+'\n','prompt')
  try {
    const code=await call('runCommand',{run,command})
    if(run!==commandId) return
    const status=code==null?tr('app.noExitCodeReceived'):`${tr('app.exitCode')} `+code
    $('commandStatus').textContent=status
    appendOutput('\n'+status+'\n',code===0?'success':'stderr')
  } catch(e) {
    if(run!==commandId) return
    $('commandStatus').textContent=tr('app.executionStopped')
    appendOutput('\n'+e.message+'\n','stderr')
  } finally {
    if(run===commandId) {
      running=false
      commandControls()
      if(active==='terminal' && !$('singlePanel').hidden) field.focus()
    }
  }
}
$('commandForm').onsubmit=e=>{e.preventDefault();runCommand().catch(report)}
$('command').oninput=commandControls
$('command').onkeydown=e=>{
  if(!['ArrowUp','ArrowDown'].includes(e.key)) return
  e.preventDefault()
  if(cursor===commandHistory.length) draft=e.target.value
  cursor=Math.min(commandHistory.length, Math.max(0,cursor+(e.key==='ArrowUp'?-1:1)))
  e.target.value=commandHistory[cursor]??draft
  commandControls()
}

const runtimes = {'lepton':'Android · Lepton','proton-stable':'Windows · Proton Stable','proton-experimental':'Windows · Proton Experimental','SteamLinuxRuntime_4-arm64':'Linux · Steam Linux Runtime 4 ARM64'}
function chooseRuntime() {
  const launch = pkg.choices.find(x=>x.entry===$('entry').value)
  const options = [launch.runtime]
  if(launch.runtime==='proton-stable') options.push('proton-experimental')
  $('runtime').innerHTML = options.map(x=>'<option value="'+esc(x)+'">'+esc(runtimes[x])+'</option>').join('')
  $('flatRow').hidden = launch.runtime !== 'lepton'
  $('flat').checked=false
}
async function inspect(kind,droppedPath) {
  if(inspecting||busy) return
  const path = droppedPath || await call('pick',{kind})
  if(!path) return
  inspecting=true
  pkg=null
  $('gameFields').hidden=true
  $('package').textContent=tr('app.checkingFormatAndSize')
  sync()
  try {
    pkg = await call('inspect',{path})
    $('package').textContent=path+' · '+pkg.files+` ${tr('app.fileS')} `+size(pkg.size)
    $('entry').innerHTML=pkg.choices.map(x=>'<option>'+esc(x.entry)+'</option>').join('')
    const base=fileLeaf(path)
    $('gameName').value=(pkg.isDirectory?base.replace(/\.zip$/i,''):base.replace(/\.[^.]+$/,'')).replace(/[^a-zA-Z0-9_-]+/g,'_').replace(/^[-_]+/,'').slice(0,63)
    chooseRuntime()
    $('gameFields').hidden=false
  } catch(e) {
    $('package').textContent=e.message
  } finally { inspecting=false;sync() }
}
async function install() {
  const name=$('gameName').value.trim(), entry=$('entry').value, runtime=$('runtime').value,flat=$('flat').checked
  if(!/^[a-zA-Z0-9][a-zA-Z0-9_-]{0,62}$/.test(name)) throw new Error(tr('app.useLatinLettersDigitsHyphensOr'))
  if(!await dialog(tr('app.install')+name+tr('app.closeQuote')+'?', '<p>'+esc(pkg.path)+'</p><p>'+esc(entry)+' · '+esc(runtimes[runtime])+'</p>'+
    `${tr('app.to')} `+esc(getDevice().host)+` ${tr('app.theAppWillTransfer')} `+size(pkg.size)+' ('+pkg.files+` ${tr('app.fileSSteamWillAddThe')}`,tr('index.install'))) return
  await transfer('install',{name,entry,runtime,flat})
}
async function steamInstall() {
  const input = $('steamId').value.trim()
  const appId = input.match(/^(?:https:\/\/store\.steampowered\.com\/app\/)?([1-9]\d{0,9})(?:\/.*)?$/i)?.[1]
  if (!appId || Number(appId)>4294967295) throw new Error(tr('app.enterANumericAppidOrA'))
  if(!await dialog(tr('app.installViaSteam'), `${tr('app.openTheInstallerForAppid')} `+appId+` ${tr('app.on')} `+esc(getDevice().host)+tr('app.confirmTheDownloadOnTheHeadset'), tr('app.open'))) return
  $('steamInstall').disabled = true
  try {
    await call('steamInstall',{appId})
    notify(`${tr('app.requestForAppid')} `+appId+` ${tr('app.sentConfirmInstallationInSteamOn')}`)
  } finally { $('steamInstall').disabled = !online || busy }
}
let librarySequence=0, library=[], libraryWarnings=[], removing=false
let gameView='installed', gameTimer, runningSnapshot='', quitting=null
let activeGames=null, launching=null, statusError=false, statusSequence=0
const gameFilters=new Map()
function leaveLibrary(){
  ++librarySequence
  ++statusSequence
  clearTimeout(gameTimer)
  resetCovers()
}
function openLibrary(detail){
  const next=detail==='running'?'running':'installed'
  if(next!==gameView){
    gameFilters.set(gameView,{search:$('gameFilter').value,source:$('gameSource').value})
    gameView=next
    $('gameFilter').value=gameFilters.get(next)?.search||''
    $('gameSource').replaceChildren(new Option(tr('index.allSources'),''))
  }
  $('gameTabs').innerHTML=gameTabs(gameView==='running'?'games:running':'games')
  $('games').scrollTop=0
  refreshLibrary()
}
let hovered=null, popupTimer=0
const tip=$('gameDescription')
function hideDescription(){
  clearTimeout(popupTimer)
  tip.hidden=true
  if(hovered) hovered.removeAttribute('aria-describedby')
  hovered=null
}
function describe(button,game){
  if(hovered!==button || !button.isConnected || !(active==='games'||active==='tool'&&button.closest('#steamFound,#metaRows'))) return
  if(game.source==='Meta'||game.metaId){
    tip.querySelector('small').textContent=game.rating?'Meta Quest · '+game.rating:'Meta Quest'
    tip.querySelector('b').textContent=game.card?.name||game.name
    tip.querySelector('p').textContent=game.card===undefined?tr('app.loadingDescriptionFromMeta'):game.card?.description||tr('app.metaStoreDescriptionUnavailable')
  }else{
    const card=canLookUp(game) ? game.card : null
    tip.querySelector('small').textContent=card?`${tr('app.steamStoreAppid')} `+card.appId:game.source
    tip.querySelector('b').textContent=card?.name || game.name
    tip.querySelector('p').textContent=card?.description || (card?tr('app.noShortDescriptionOnSteam'):
      game.source===tr('app.steamRuntimes')?tr('app.aComponentRequiredToRunGames'):
      !canLookUp(game)?tr('app.enableLookUpNonSteamGames'):
      game.storeError?tr('app.steamStoreUnavailableClickRefreshTo'):
      game.card===null?tr('app.noExactSteamStoreMatch'):tr('app.loadingSteamDescription'))
  }
  button.setAttribute('aria-describedby','gameDescription')
  tip.hidden=false
  const box=button.getBoundingClientRect()
  const x=box.right+tip.offsetWidth+15<innerWidth ? box.right+10 : box.left-tip.offsetWidth-10
  tip.style.left=Math.max(8,Math.min(x,innerWidth-tip.offsetWidth-8))+'px'
  tip.style.top=Math.max(8,Math.min(box.top,innerHeight-tip.offsetHeight-10))+'px'
}
const canLookUp=g=>g.source==='Steam'||g.source==='Meta'||!!g.metaId||(g.source!==tr('app.steamRuntimes') && $('matchGames').checked)
function paintCover(button,g){
  if(!button.isConnected) return
  if(canLookUp(g) && /^data:image\/(jpeg|png|webp);base64,/.test(g.card?.cover) && !button.querySelector('img')){
    const img=new Image()
    img.alt=''
    img.draggable=false
    img.onerror=()=>img.remove()
    img.src=g.card.cover
    button.append(img)
  }
  if(hovered===button && !tip.hidden) describe(button,g)
}
async function loadCover(button,g){
  if(!canLookUp(g) || !online || active!=='games') return
  if(g.card===undefined) {
    g.request ??= (g.metaId?call('metaCard',{id:g.metaId,slot:g.slot}):call('storeCard',{slot:g.slot,runningId:gameView==='running'?g.runningId:undefined,byTitle:$('matchGames').checked}))
      .catch(()=>{g.storeError=true;return null})
    g.card=await g.request
  }
  paintCover(button,g)
}
const covers=new IntersectionObserver(entries=>{
  for(const entry of entries){
    if(!entry.isIntersecting || !entry.target.isConnected) continue
    covers.unobserve(entry.target)
    loadCover(entry.target,library[entry.target.dataset.cover])
  }
},{root:$('games'),rootMargin:'140px 0px'})
function resetCovers(){
  hideDescription()
  covers.disconnect()
}
function bindCover(button){
  const g=library[button.dataset.cover]
  if(g.card) paintCover(button,g)
  else if(canLookUp(g)) covers.observe(button)
  const show=()=>{
    hideDescription()
    hovered=button
    loadCover(button,g)
    popupTimer=setTimeout(()=>describe(button,g),180)
  }
  button.onmouseenter=button.onfocus=show
  button.onmouseleave=button.onblur=()=>{if(hovered===button)hideDescription()}
}
$('games').addEventListener('scroll',hideDescription)
window.addEventListener('resize',hideDescription)
window.addEventListener('blur',hideDescription)
$('matchGames').onchange=()=>{
  call('matchGames',{enabled:$('matchGames').checked}).catch(report)
  drawLibrary()
}
function runningFor(g){
  if(gameView==='running')return g.runningId
  return activeGames?.get(g.launchId)||activeGames?.get(g.source==='Flatpak'?'flatpak:'+g.appId:'')
}
function gameButton(g){
  const live=gameView==='running'
  const disabled=busy||!online||quitting
  if(runningFor(g))return '<button class="'+(live?'remove':'stopGame')+'" data-quit="'+g.index+'" '+(disabled?'disabled':'')+'>'+
    icon('power')+(quitting===g?tr('app.stopping'):tr('app.stop'))+'</button>'
  if(!g.launchId)return '<span class="gameUnavailable">'+(g.source===tr('app.steamRuntimes')?tr('app.steamComponent'):tr('app.noLaunchShortcut'))+'</span>'
  const pending=launching?.id===g.launchId
  const label=pending?tr('app.launching'):statusError?tr('app.checkStatus'):!activeGames?tr('app.checking'):tr('app.play')
  return '<button class="green playGame" data-play="'+g.index+'" '+
    (disabled||pending||(!activeGames&&!statusError)?'disabled':'')+'>'+icon(statusError?'refresh':'play')+label+'</button>'
}
function updateGameActions(){
  if(online)homeLauncher.update()
  for(const slot of all('#library [data-primary]')){
    const game=library[slot.dataset.primary]
    if(!game)continue
    const content=gameButton(game)
    if(slot._content!==content){
      slot.innerHTML=content
      slot._content=content
    }
  }
}
async function checkInstalled(){
  const seq=++statusSequence
  try{
    const games=await call('runningGames')
    if(seq!==statusSequence||!online||(!launching&&(active!=='games'||gameView!=='installed')))return
    activeGames=new Map()
    for(const g of games){
      activeGames.set(g.appId,g.appId)
      if(g.devkitId)activeGames.set('devkit:'+g.devkitId,g.appId)
    }
    if(launching){
      if(activeGames.has(launching.id))launching=null
      else if(Date.now()>launching.until){
        notify(tr('app.launchOf')+launching.name+tr('app.hasNotBeenConfirmedCheckYour'),true)
        launching=null
      }
    }
    statusError=false
  }catch(e){
    if(seq!==statusSequence)return
    if(!statusError)report(e)
    statusError=true
    activeGames=null
    if(launching&&Date.now()>launching.until)launching=null
  }finally{
    if(seq===statusSequence){
      updateGameActions()
      scheduleRunning()
    }
  }
}
async function playGame(game,quick=false){
  if(!online||busy||powerPending||quitting||!game?.launchId)return
  if(!quick){
    if(gameView!=='installed')return
    if(statusError)return checkInstalled()
    if(!activeGames||runningFor(game)||launching?.id===game.launchId)return
  }
  if(launching)return notify(tr('app.waitFor')+launching.name+tr('app.closeQuote')+'.')
  clearTimeout(gameTimer)
  ++statusSequence
  const request=launching={id:game.launchId,name:game.name,until:Date.now()+25000}
  updateGameActions()
  try{
    await call('launchGame',{slot:game.slot,id:game.launchId,quick})
    return true
  }catch(e){
    if(launching===request)launching=null
    throw e
  }finally{
    if(online&&(launching===request||active==='games'&&gameView==='installed'))await checkInstalled()
    else if(online)homeLauncher.update()
  }
}
function drawLibrary(){
  resetCovers()
  const search=$('gameFilter').value.trim().toLowerCase()
  const source=$('gameSource').value
  const visible=library.filter(g=>(!source || source===g.source) &&
    [g.name,g.appId,g.path,g.source,runtimes[g.runtime]||g.runtime].join(' ').toLowerCase().includes(search))
  const live=gameView==='running'
  $('gameCount').textContent=live&&!search&&!source?`${tr('app.runningCount')} `+library.length:`${tr('app.showing')} `+visible.length+` ${tr('app.of')} `+library.length
  const warning=libraryWarnings.length?'<div class="scanWarning" title="'+esc(libraryWarnings.join('\n'))+
    `">${tr('app.couldNotReadSomeSources')}`+libraryWarnings.length+`${tr('app.hoverHereForAList')}</div>`:''
  $('library').innerHTML=warning+(visible.map(g=>{
    const meta=[g.source, g.appId && !g.appId.includes(':') && (g.source==='Flatpak'?g.appId:'AppID '+g.appId), runtimes[g.runtime]||g.runtime].filter(Boolean).join(' · ')
    const symbol=g.runtime==='lepton'?'android':g.runtime?.startsWith('proton-')?'windows':g.source===tr('app.linuxGames')?'linux':'game'
    const hint=g.metaId&&profileState(g,g.profile)
    const primary='<div class="gamePrimary" data-primary="'+g.index+'"></div>'
    const actions=live
      ? `<span class="gameLive"><i class="dot on"></i>${tr('app.runningBadge')}</span>`+primary
      : primary+(g.path?'<button class="gray" title="'+esc(g.path)+'" data-directory="'+esc(g.path)+'">'+icon('folder')+`${tr('index.files')}</button>`:'')+
        '<button class="remove" data-remove="'+g.index+'" '+(busy?'disabled':'')+'>'+ (g.uninstall?icon('trash')+(g.uninstall==='desktop'?tr('app.removeShortcut'):tr('app.delete')):icon('info')+tr('app.howToUninstall'))+'</button>'
    return '<article class="library"><button class="cover" data-cover="'+g.index+`" aria-label="${tr('app.gameDescription')} `+esc(g.name)+'">'+
      icon(symbol)+'<span>'+esc(g.name)+'</span></button>'+
      '<div class="gameInfo"><b title="'+esc(g.name)+'">'+esc(g.name)+'</b>'+
      '<div class="gameMeta"><span title="'+esc(meta)+'">'+esc(meta)+'</span>'+(g.size>0?'<small>'+size(g.size)+'</small>':'')+'</div>'+
      (hint?'<span class="profileHint">'+esc(hint)+' · Meta</span>':'')+
      '<div class="gameActions">'+actions+'</div></div></article>'
  }).join('') || empty(library.length?tr('app.noGamesFoundCheckYourFilter'):
    live?tr('app.noGamesAreRunningOnThe'):tr('app.noInstalledGamesFound'),false,'game'))
  all('[data-cover]').forEach(bindCover)
  updateGameActions()
}
function setLibrary(result){
  library=result.games.map((game,slot)=>({...game,source:displayLabel(game.source),slot,profile:result.profiles?.[game.metaPackage]})).sort((a,b)=>a.name.localeCompare(b.name,uiLocale,{numeric:true}))
  library.forEach((g,index)=>g.index=index)
  libraryWarnings=result.warnings
  const selected=$('gameSource').value||gameFilters.get(gameView)?.source
  gameFilters.delete(gameView)
  const sources=[...new Set(library.map(g=>g.source))].sort()
  $('gameSource').replaceChildren(new Option(tr('index.allSources'),''), ...sources.map(s=>new Option(s,s)))
  if(sources.includes(selected)) $('gameSource').value=selected
  drawLibrary()
}
$('gameFilter').oninput=drawLibrary
$('gameSource').onchange=drawLibrary
function scheduleRunning(){
  clearTimeout(gameTimer)
  if((active!=='games'&&!launching)||!online)return
  gameTimer=setTimeout(()=>{
    if(launching&&Date.now()>launching.until){
      notify(tr('app.launchOf')+launching.name+tr('app.hasNotBeenConfirmedCheckYour'),true)
      launching=null
      updateGameActions()
    }
    if(active!=='games'&&!launching)return
    if((!launching&&document.hidden)||$('dialog').open||quitting||removing)scheduleRunning()
    else if(active!=='games'||gameView==='installed')checkInstalled()
    else refreshLibrary(true)
  },launching?1800:6000)
}
async function refreshLibrary(background=false){
  if(active!=='games')return
  clearTimeout(gameTimer)
  const live=gameView==='running'
  const cur=++librarySequence
  ++statusSequence
  if(!background){
    activeGames=null
    statusError=false
    resetCovers()
    library=[]
    libraryWarnings=[]
    runningSnapshot=''
    $('gameCount').textContent=''
    $('refreshLibrary').disabled=$('gameSource').disabled=$('gameFilter').disabled=$('matchGames').disabled=true
    $('library').innerHTML=online?empty(live?tr('app.checkingRunningGames'):tr('app.readingSteamAndNonSteamLibraries'),false,'game'):
      empty(`${tr('app.connectYourHeadsetToView')} `+(live?tr('app.runningAdjective'):tr('app.installed'))+` ${tr('app.games')}`,true,'game')
  }
  if(!online) return
  try {
    const result=await call(live?'runningGames':'library')
    if(!online || cur!==librarySequence) return
    if(live){
      // Never use installed games as a fallback, even if the request fails.
      const signature=JSON.stringify(result)
      if(background && signature===runningSnapshot)return
      runningSnapshot=signature
      setLibrary({games:result.map(game=>({...game,runningId:game.appId})),warnings:[]})
    }else{
      setLibrary(result)
      checkInstalled()
    }
    $('gameSource').disabled=$('gameFilter').disabled=$('matchGames').disabled=false
  } catch(e) {
    if(cur!==librarySequence)return
    resetCovers()
    library=[]
    runningSnapshot=''
    $('gameCount').textContent=''
    $('gameSource').disabled=$('gameFilter').disabled=$('matchGames').disabled=true
    $('library').innerHTML=empty((live?`${tr('app.couldNotCheckRunningGames')} `:'')+e.message,false,'game')
  } finally {
    if(cur===librarySequence){
      $('refreshLibrary').disabled=!online
      if(live)scheduleRunning()
    }
  }
}
async function quitGame(game){
  if(!online||busy||quitting||!game)return
  const appId=runningFor(game)
  if(!appId)return
  const consent=await dialog(tr('app.stopTitle')+game.name+tr('app.closeQuote')+'?',
    tr('app.ifTheGameStopsRespondingThe'),
    tr('app.stop'),false,true)
  if(!consent||!online||busy||active!=='games'||!library.includes(game)||runningFor(game)!==appId)return
  clearTimeout(gameTimer)
  ++statusSequence
  quitting=game
  updateGameActions()
  $('refreshLibrary').disabled=true
  try{
    await call('quitGame',{appId})
  }finally{
    if(quitting===game){
      quitting=null
      $('refreshLibrary').disabled=!online
      if(active==='games'&&online){
        if(gameView==='running')await refreshLibrary()
        else await checkInstalled()
      }
    }
  }
}
async function removeGame(game){
  if(!online || busy || !game) return
  const message={
    steam:tr('app.confirmRemovalInSteamOnThe'),
    desktop:tr('app.onlyThisLinuxAppMenuShortcut'),
    devkit:tr('app.thisRemovesTheDevkitShortcutLaunch'),
    lepton:tr('app.theApkFolderAndAllIts'),
    flatpak:tr('app.flatpakWillUninstallTheAppAnd')
  }[game.uninstall]
  if(!message || !game.token){
    const guide=game.source===tr('app.steamShortcuts')?tr('app.onYourHeadsetOpenLibraryNon'):
      game.source===tr('app.steamRuntimes')?tr('app.otherGamesMayNeedThisRuntime'):
      game.source==='Lutris'?tr('app.openTheGameMenuInLutris'):
      ['GOG','Epic Games','Amazon Games','Heroic'].includes(game.source)?tr('app.openTheGameMenuInHeroic'):
      tr('app.theInstallationFilesCannotBeIdentified')
    return dialog(tr('app.howToUninstallTitle')+game.name+tr('app.closeQuote'),guide+` ${tr('app.thenClickRefresh')}`)
  }
  const version=librarySequence
  const shortcut=game.uninstall==='desktop'
  const target=shortcut?game.shortcutPath:game.path
  const detail=[getDevice().host, game.source, game.source==='Steam'?'AppID '+game.appId:game.appId, game.size>0?size(game.size):''].filter(Boolean).join(' · ')
  const body='<p>'+esc(detail)+'</p><p>'+(shortcut?'':`${tr('app.closeTheGameOnTheHeadset')} `)+message+'</p>'+(target?'<p class="removePath">'+esc(target)+'</p>':'')
  const title=shortcut?tr('app.removeShortcutTitle')+game.name+tr('app.closeQuote')+'?':tr('app.uninstall')+game.name+tr('app.fromTheHeadsetQuestion')
  if(!await dialog(title,body,game.uninstall==='steam'?tr('app.openSteam'):shortcut?tr('app.removeShortcut'):tr('app.delete'),false,true)) return
  if(!online || busy || version!==librarySequence) return
  busy=removing=true
  $('refreshLibrary').disabled=true
  transferStatus(tr('app.uninstalling')+' '+game.name)
  sync()
  let pending=false
  try {
    const result=await call('removeGame',{token:game.token})
    pending=!!result.requested
    if(pending) notify(tr('app.confirmRemovalOf')+game.name+tr('app.inSteamOnTheHeadsetThen'))
    else if(result.removed) notify(shortcut?tr('app.shortcut')+game.name+tr('app.removed'):tr('app.game')+game.name+tr('app.removedFromTheHeadset'))
    else throw new Error(tr('app.theHeadsetDidNotConfirmRemoval'))
  } finally {
    busy=removing=false
    transferStatus(null)
    $('refreshLibrary').disabled=!online
    sync()
    if(active==='files') loadPane('remote',home)
    else panes.remote.ready=false
    if(active==='games' && online) await refreshLibrary()
    if(pending){
      const current=librarySequence
      setTimeout(()=>{
        if(online && current===librarySequence && active==='games' && !busy && !$('dialog').open) refreshLibrary()
      },12000)
    }
  }
}

async function action(key) {
  switch(key) {
    case 'prev': if(position>0) go(history[--position],false); break
    case 'next': if(position<history.length-1) go(history[++position],false); break
    case 'connect': if(online) await disconnect(); else await connect(); break
    case 'links': await chooseConnection(); break
    case 'speedTest': return speedTest.open()
    case 'phone':
      go('control:settings')
      if($('phonePanel').hidden)$('phoneButton').click()
      else $('phonePanel').scrollIntoView({block:'nearest'})
      break
    case 'framePort': await framePortUpdates(); break
    case 'byName': await connect(false,true);break
    case 'key': {
      const file=await call('pick',{kind:'key'})
      if(file) $('keyPath').value=file
      break
    }
    case 'eye': $('secret').type=$('secret').type==='text'?'password':'text';break
    case 'toggleAuto': await setAuto(!matchingLogin()?.autoConnect);break
    case 'forgetPassword': {
      const p=matchingLogin()
      if(!p?.hasPassword || connecting) return
      if(await dialog(tr('app.forgetPassword'), `${tr('app.deleteTheSavedPasswordFor')} `+esc(p.user)+'@'+esc(p.host)+` ${tr('app.fromThisPcYourProfileAnd')}`, tr('app.delete'))) {
        profiles=await call('forgetPassword',{endpoint:p.endpoint})
        auth()
        notify(tr('app.savedPasswordDeleted'))
      }
      break
    }
    case 'new':
      await switchProfile(-1)
      break
    case 'forget':
      if(online || !profiles[selectedProfile]) return
      if(await dialog(tr('app.deleteProfile'), `${tr('app.profile')} `+esc(getDevice().host)+`, ${tr('app.hostKeyAndSavedPasswordWill')}`,tr('app.delete'))) {
        profiles=await call('forget',{endpoint:getDevice().endpoint})
        setProfile(0)
      }
      break
    case 'fingerprint': await dialog(tr('app.sshHostKey'),esc(getDevice().fingerprint || tr('app.theKeyWillAppearOnFirst'))); break
    case 'log':
      if(await dialog(tr('index.eventLog'),logs.map(x=>'<article><time>'+esc(x.time)+'</time>'+esc(x.text)+'</article>').join('')||tr('app.noEventsYet'),tr('diagnostics.title')))
        await showDiagnostics()
      break
    case 'diagnostics': return showDiagnostics()
    case 'guide':
      await dialog(tr('app.connectingSteamFrame'),
        tr('app.sshGuide'))
      break
    case 'commanderSettings': return commanderSettings()
    case 'updates': return checkCommanderUpdates()
    case 'about': {
      const license=(await call('license')).trim().split(/\r?\n\s*\r?\n/).map(p=>p.replace(/\s+/g,' ')).join('\n\n')
      const components=await call('components')
      const closed=dialog('Frame Commander · '+appVersion,`${tr('app.independentSteamFrameManagerForWindows')}\n\n`+
        `${tr('app.sshAndSftpViaSshNet')} `+
        `${tr('app.appCatalogProvidedByFDroid')}\n\n`+
        `${tr('app.thanksToSpoopyghosty0AndTheContributors')} <a href="https://github.com/spoopyghosty0/frameport" target="_blank" rel="noopener noreferrer">FramePort</a> ${tr('app.forTheQuestCompatibilityDatabaseRecipes')}\n\n`+
        '<button class="gray" id="showComponents" aria-controls="components" aria-expanded="false">'+icon('down')+` ${tr('app.thirdPartyComponents')}</button>`+
        '<div id="components" hidden>'+components+'</div>'+
        '<div id="aboutLicense">'+esc(license)+'</div>','',false,false,true)
      $('showComponents').onclick=()=>{
        $('components').hidden=!$('components').hidden
        $('showComponents').setAttribute('aria-expanded',String(!$('components').hidden))
        if(!$('components').hidden)$('showComponents').scrollIntoView({block:'start'})
      }
      await closed
      break
    }
    case 'pause':
      paused=!paused
      updateMonitorContext()
      $('pause').textContent=paused?tr('app.resume'):tr('index.pause')
      if(paused) $('meta').textContent=tr('app.chartsPausedDataCollectionContinues')
      else paintStats()
      break
    case 'pickfile': await inspect('file');break
    case 'pickdir': await inspect('folder');break
    case 'install': await install();break
    case 'steamInstall': await steamInstall();break
    case 'library': await refreshLibrary();break
    case 'stopCommand':
      $('stopCommand').disabled=true
      await call('stopCommand')
      break
    case 'cancel': await call('cancel');break
  }
}
const linkWarning=tr('app.theCurrentSshAndSftpConnection')
function checkSwitch(){
  if(connecting||disconnecting||busy||running||powerPending||launching||quitting)throw new Error(tr('app.finishTheCurrentOperationOrConsole'))
}
async function switchProfile(index){
  checkSwitch()
  const next=profiles[index], resume=online
  if(resume){
    const target=next?`${tr('app.switchTo')} `+next.user+'@'+next.host+'?':tr('app.addAConnection')
    if(!await dialog(target,linkWarning,tr('app.continue'),false,true))return
    checkSwitch()
    await disconnect()
  }
  setProfile(index)
  if(!next)$('host').select()
  else if(next.canUsePassword||next.keyPath)await connect()
  else $('secret').focus()
}
// Windows notifies the host about USB arrival and address changes separately.
// No periodic discovery or SSH requests are needed in the background.
function scheduleLinkCheck(delay=450,retries=2){
  clearTimeout(linkTimer)
  linkTimer=setTimeout(()=>checkCable(retries),delay)
}
async function checkCable(retries=2){
  const seq=++linkCheck
  const status=await call('usbStatus').catch(()=>({state:'unavailable'}))
  if(seq!==linkCheck)return
  const removed=status.state==='missing'||status.state==='disabled'
  cable=status
  if(removed&&routeChoice?.mode==='usb')routeChoice=null
  reflect()
  if(retries && status.state==='address')scheduleLinkCheck(1800,retries-1)
  if(removed && online && getDevice().viaUsb){
    if(busy||connecting){scheduleLinkCheck(1500);return}
    if(refreshRoutes&&$('dialog').open)$('dialog').close('no')
    notify(tr('usb.disconnected'),true)
    disconnect().catch(report)
  }else if(refreshRoutes)refreshRoutes()
}
async function chooseConnection(){
  checkSwitch()
  const row=(iconName,title,note,data,disabled=false,current=false)=>
    '<button class="linkRow'+(current?' current':'')+'" '+data+(disabled||current?' disabled':'')+'>'+
    icon(iconName)+'<span><b>'+esc(title)+'</b><small>'+esc(note)+'</small></span>'+
    (current?icon('check'):disabled?'':icon('right'))+'</button>'
  const devices=profiles.map((p,i)=>row('vr',p.user+'@'+p.host+':'+p.port,
    [online&&selectedProfile===i?tr('app.currentConnection'):'',p.addressHint,p.keyPath?tr('index.sshKey'):p.canUsePassword?tr('app.passwordSaved'):tr('app.passwordLogin')].filter(Boolean).join(' · '),
    'data-profile="'+i+'"',online&&selectedProfile===i)).join('')
  const routes='<div class="linkTitle"><h2>'+tr('app.headsetNetwork')+'</h2>'+
    (online?'<button class="text-btn" id="linkSpeed">'+icon('stats')+esc(tr('speed.title'))+'</button>':'')+
    '</div><div id="linkRoutes" role="status">'+tr('app.checkingWiFiAndValveAdapter')+'</div>'
  const closed=dialog(tr('index.switchConnection'),'<div class="linkList">'+routes+'<h2>'+tr('app.sshProfiles')+'</h2>'+devices+
    row('plus',tr('app.addConnection'),tr('app.enterAddressAndCredentials'),'data-profile="-1"')+'</div>')
  const list=$('body').querySelector('.linkList'),dest=$('linkRoutes')
  $('dialog').querySelector('[value=no]').focus({preventScroll:true})
  let choice,seq=0
  if($('linkSpeed'))$('linkSpeed').onclick=()=>{choice={speed:true};$('dialog').close()}
  list.onclick=e=>{
    const b=e.target.closest('.linkRow')
    if(!b||b.disabled)return
    choice=b.dataset
    $('dialog').close()
  }
  async function refresh(){
    const token=++seq
    try{
      const {adapters,radios,connected,usb}=await call('valve',{action:'status',id:''})
      if(token!==seq||!dest.isConnected)return
      if(usb){cable=usb;reflect()}
      const current=adapters.find(a=>a.peer&&a.peer===connected)
      const wired=online&&getDevice().viaUsb
      const wireless=online&&!wired&&!current&&!getDevice().viaValve
      const wifi=radios.find(r=>!r.ap&&r.ip&&r.ip!==current?.peer)
      const currentText=tr('app.currentConnectionLabel')+' '+connected
      const selected=matchingLogin()
      const savedWifi=selected?.wifiHint||$('host').value||tr('usb.wifiAddress')
      const usbInfo=usb?.peer?[usb.name,usb.peer].filter(Boolean).join(' · '):tr('usb.'+(usb?.state||'missing'))
      dest.innerHTML=row('plug','USB-C',wired?currentText:usbInfo,'data-route="usb"',!usb?.peer,wired)+
        row('wifi','Wi-Fi',wireless?currentText:online?wifi?.ip||tr('app.headsetNotConnectedToWiFi'):savedWifi,
          'data-route="wifi" data-adapter-id="'+esc(current?.id)+'"',online&&!wifi,wireless)+
        (adapters.map(a=>row('wifi',tr('app.valveAdapter')+(adapters.length>1?' · '+a.name:''),
          a===current?currentText:adapterStatus(a,true),
          'data-route="direct" data-adapter-id="'+esc(a.id)+'" data-peer="'+esc(a.peer)+'"',!a.enabled||!!a.problem||!a.peer,a===current)).join('')||
          row('wifi',tr('app.valveAdapter'),tr('app.connectTheUsbAdapterAndPair'),'data-route="direct"',true))
    }catch(e){if(token===seq)dest.textContent=tr('app.couldNotCheckNetwork')+' '+e.message}
  }
  refreshRoutes=refresh
  refresh()
  await closed
  ++seq
  if(refreshRoutes===refresh)refreshRoutes=null
  if(choice?.speed)return speedTest.open()
  if(choice?.route){
    if(online)return switchRoute(choice.route,choice.adapterId,()=>active==='home'&&online)
    routeChoice={mode:choice.route,id:choice.adapterId,peer:choice.peer}
    $('directIp').value=''
    reflect()
    if($('secret').value||matchingLogin()?.canUsePassword&&$('auth').value==='password')await connect()
    else{notify(tr('usb.login'));$('secret').focus()}
  }else if(choice?.profile!==undefined)await switchProfile(Number(choice.profile))
}
function showMenu(button) {
  const settings = [[online?tr('app.disconnect'):tr('app.connection'),'page','home'],[tr('app.sshHostKey'),'act','fingerprint'],[tr('index.addDevice'),'act','new']]
  if(matchingLogin()?.canUsePassword && $('auth').value==='password') settings.push([(matchingLogin().autoConnect?tr('app.disable'):tr('app.enable'))+` ${tr('app.autoConnectStatus')}`,'act','toggleAuto'])
  if(matchingLogin()?.hasPassword) settings.push([tr('index.forgetPassword'),'act','forgetPassword'])
  if(online) settings[0]=[tr('app.disconnect'),'act','connect']
  else if(profiles[selectedProfile]) settings.push([tr('app.deleteProfileButton'),'act','forget'])
  settings.unshift([tr('index.headsetControls'),'mode','settings'],[tr('index.appsAndTools'),'mode','tools'],[tr('speed.title'),'act','speedTest'])
  const menus = {
    app:[[tr('index.addDevice'),'act','new'],[tr('index.eventLog'),'act','log'],[tr('settings.menu'),'act','commanderSettings'],[tr('app.exit'),'win','close']],
    view:[...Object.entries(tabs).map(([id,title])=>[title,'page',id]),[tr('app.metaStore'),'tool','metaLibrary'],['F-Droid','tool','appStore'],[tr('app.communityModules'),'tool','community']],
    games:[[tr('app.installedTab'),'page','games'],[tr('app.runningTab'),'page','games:running'],[tr('index.installGame'),'page','installer'],[tr('app.devkitFolder'),'place','games'],[tr('app.valveGuide'),'help','install']],
    help:[[tr('app.sshSetup'),'act','guide'],[tr('app.valveDocumentation'),'help','debug'],[tr('release.title'),'act','updates'],[tr('diagnostics.title'),'act','diagnostics'],[tr('app.frameportDatabaseUpdates'),'act','framePort'],[tr('app.about'),'act','about']],
    profile:settings,settings
  }
  const menu=$('menu'), rect=button.getBoundingClientRect()
  menu.innerHTML=menus[button.dataset.menu].map(([label,kind,value])=>'<button data-'+kind+'="'+value+'">'+label+'</button>').join('')
  menu.hidden=false
  menu.style.left=Math.min(rect.left,innerWidth-menu.offsetWidth-5)+'px'
  menu.style.top=(rect.bottom+3)+'px'
}
async function click(e) {
  const b=e.target.closest('button,[data-index]')
  if (!b?.dataset.menu) $('menu').hidden=true
  if(!b) return
  const d=b.dataset
  if(d.menu) return showMenu(b)
  if(d.page) return go(d.page)
  if(d.mode) return showControls(d.mode)
  if(d.tool) return openTool(d.tool)
  if(d.power) return powerAction(d.power)
  if(d.win) return call('window',{action:d.win})
  if(d.help) return call('help',{topic:d.help})
  if(d.act) return action(d.act)
  if(d.group){
    history[position]=d.group==='all'?'stats':'stats:'+d.group
    highlightShortcut(history[position])
    return chooseGroup(d.group)
  }
  if(d.radio){wifiSource=d.radio;paintStats();return}
  if(d.device!==undefined) {
    if(Number(d.device)===selectedProfile) go('home')
    else if(online)await switchProfile(Number(d.device))
    else setProfile(Number(d.device))
    return
  }
  if(d.directory && online) return go('files',true,d.directory)
  if(d.play!==undefined) return playGame(library[d.play])
  if(d.quit!==undefined) return quitGame(library[d.quit])
  if(d.remove!==undefined) return removeGame(library[d.remove])
  if(d.place) {
    if(!online) {
      go('home')
      notify(tr('app.connectYourHeadsetToOpenThis'))
      return
    }
    return go('files',true,placePath(d.place))
  }
  if(d.copy)return copyBetweenPanes(d.copy==='up'?'local':'remote')
  const side=b.closest('[data-side]')?.dataset.side
  if(!side) return
  if(d.file) return fileAction(side,d.file)
  if(d.index!==undefined) return selectRow(side,Number(d.index),e.ctrlKey,e.shiftKey)
  if(d.sort && panes[side].ready) {
    const p=panes[side]
    p.reverse=p.sort===d.sort && !p.reverse
    p.sort=d.sort
    drawPane(side)
  }
}
document.addEventListener('click',e=>click(e).catch(report))
document.addEventListener('keydown',e=>{
  if($('copyProgress').open || $('speedTest').open || $('ptyScreen').contains(e.target))return
  if(e.key==='Escape') { $('menu').hidden=true;hideDescription() }
  if(e.altKey && e.key==='ArrowLeft') action('prev')
  if(e.altKey && e.key==='ArrowRight') action('next')
})
$('login').onsubmit=e=>{e.preventDefault();connect().catch(report)}
$('auth').onchange=auth
$('remember').onchange=()=>{ $('autoLabel').hidden = !$('remember').checked }
$('autoConnect').onchange=()=>setAuto($('autoConnect').checked).catch(report)
$('entry').onchange=chooseRuntime
$('sideFilter').oninput=sidebar
$('sensorFilter').oninput=paintStats
$('duration').onchange=paintStats
for(const key of ['host','user','port']) $(key).oninput=()=>{ routeChoice=null;auth();reflect() }
$('directIp').oninput=()=>{routeChoice=null;reflect()}
$('secret').oninput=()=>{ $('eye').hidden = !$('secret').value && !!matchingLogin()?.canUsePassword && $('auth').value==='password' }
chooseGroup('all')
setProfile(0)
call('init').then(async data=>{
  languageSelected=data.languageSelected
  lightMonitoring=data.lightMonitoring
  companionAutoStart=data.companionAutoStart!==false
  companionSharing=data.companionSharing!==false
  showCompanionLink(data.linkStatus)
  if(data.streaming)streamQuality=data.streaming
  updateMonitorContext()
  shortcutIds=readShortcuts(data.shortcuts)
  profiles=data.profiles
  checkCable()
  $('matchGames').checked=!!data.matchGames
  setProfile(0)
  const section=sessionStorage.getItem('commanderSection')
  sessionStorage.removeItem('commanderSection')
  if(data.home){
    home=data.home
    layout=data.layout
    online=true
    if(data.sample && data.sample.at>lastSample)collect(data.sample.packet,data.sample.at)
    if(data.mediaProgress)mediaProgress(data.mediaProgress)
    auth()
    sync()
    companionConnectionChanged()
  }
  if(section){
    const [page,tool]=section.split(':')
    if(Object.hasOwn(tabs,page)||page==='tool'&&toolPages.has(tool))go(section)
  } else if(data.home)go('home',false)
  if((data.checkModuleUpdates??data.checkUpdates)&&!section)scheduleModuleFeedCheck()
  if(data.checkUpdates&&!section)setTimeout(async()=>{
    checkCommanderUpdates(true).catch(()=>{})
    try {
      const catalogRevision=await call('framePortRevision')
      await checkProfiles(null,{checkUpdates:true,catalogRevision})
    } catch { /* Optional background check. Manual updates remain available. */ }
  },3000)
  if (data.autoConnect) {
    try { await connect(true) }
    catch(e) { notify(`${tr('app.couldNotConnectAutomatically')} `+e.message,true) }
  }
  window.frameBridge?.ready?.()
}).catch(report)
