'use strict'
let streamQuality={fps:60,width:1920,bitrate:10000,encoder:'auto'}
function encoderName(id){
  return id==='iris'?'Qualcomm Iris':tr(id==='cpu'?'surface.encoderCpu':'surface.encoderAuto')
}
function qualityMarkup(){
  const field=(id,label,values,format)=>`<label>${tr('surface.'+label)}
    <select id="stream-${id}" data-quality="${id}">${values.map(n=>`<option value="${n}">${format(n)}</option>`).join('')}</select></label>`
  return `<div class="streamQuality">
    ${field('fps','frameRate',[15,30,45,60],n=>n+' FPS')}
    ${field('width','resolution',[960,1280,1920],n=>n+' × '+n*9/16)}
    ${field('bitrate','videoBitrate',[2400,5000,10000],n=>(n/1000).toLocaleString(uiLocale)+' '+tr('surface.mbps'))}
    ${field('encoder','encoder',['auto','iris','cpu'],encoderName)}
    </div><p>${tr('surface.qualityNote')}</p>`
}
function mountQuality(host){
  const selects=[...host.querySelectorAll('[data-quality]')]
  function show(locked,quality=streamQuality){
    for(const select of selects){
      select.disabled=locked
      select.value=quality[select.dataset.quality]
    }
  }
  show(false)
  for(const select of selects)select.onchange=()=>{
    const key=select.dataset.quality
    streamQuality={...streamQuality,[key]:key==='encoder'?select.value:Number(select.value)}
    // The paired phone owns its own preferences and never writes to the PC's settings.
    if(typeof call==='function')call('streamQuality',streamQuality).catch(report)
  }
  return show
}

const SurfaceMedia=window.MediaSource||window.ManagedMediaSource
const canStream=SurfaceMedia?.isTypeSupported('video/mp4; codecs="avc1.42C01F"')
function decodeFragment(value){
  if(Uint8Array.fromBase64)return Uint8Array.fromBase64(value)
  const raw=atob(value),bytes=new Uint8Array(raw.length)
  for(let i=0;i<raw.length;i++)bytes[i]=raw.charCodeAt(i)
  return bytes
}

// The WebView and the paired phone use their existing authenticated channels.
// Request one bounded, independently decodable fragment at a time.
async function playSurface(video,request,source,signal,onFrame){
  const streamId=crypto.randomUUID()
  const media=new SurfaceMedia(),url=URL.createObjectURL(media)
  const opened=new Promise((resolve,reject)=>{
    media.addEventListener('sourceopen',resolve,{once:true})
    signal.addEventListener('abort',()=>reject(signal.reason),{once:true})
  })
  let buffer,frameCallback,tick
  signal.addEventListener('abort',()=>{
    clearInterval(tick)
    if(frameCallback!==undefined)video.cancelVideoFrameCallback(frameCallback)
    video.pause()
    video.removeAttribute('src')
    video.load()
    URL.revokeObjectURL(url)
    request({action:'streamStop',streamId}).catch(()=>{})
  },{once:true})
  video.disableRemotePlayback=true
  video.muted=true
  video.src=url
  const update=op=>new Promise((resolve,reject)=>{
    buffer.onupdateend=resolve
    buffer.onerror=buffer.onabort=()=>reject(Error(tr('surface.streamStopped')))
    op()
  })
  const [,first]=await Promise.all([opened,request({action:'streamStart',source,streamId,quality:streamQuality})])
  signal.throwIfAborted()
  buffer=media.addSourceBuffer('video/mp4; codecs="'+first.codec+'"')
  await update(()=>buffer.appendBuffer(decodeFragment(first.init)))
  signal.throwIfAborted()
  let packet=first,previous=performance.now(),frames=0,started=false
  if(video.requestVideoFrameCallback){
    const count=(_,info)=>{frames=info.presentedFrames;frameCallback=video.requestVideoFrameCallback(count)}
    frameCallback=video.requestVideoFrameCallback(count)
  }
  function presented(){
    if(video.requestVideoFrameCallback)return frames
    const q=video.getVideoPlaybackQuality()
    return q.totalVideoFrames-q.droppedVideoFrames
  }
  let last=presented()
  tick=setInterval(()=>{
    const now=performance.now(),n=presented()
    onFrame((n-last)*1000/(now-previous))
    previous=now;last=n
  },1000)
  while(!signal.aborted){
    if(video.error)throw Error(tr('surface.streamStopped'))
    await update(()=>buffer.appendBuffer(decodeFragment(packet.data)))
    signal.throwIfAborted()
    const ranges=buffer.buffered
    if(ranges.length){
      const start=ranges.start(ranges.length-1),end=ranges.end(ranges.length-1)
      if(video.currentTime<start||end-video.currentTime>.85)video.currentTime=Math.max(start,end-.28)
      if(!started){
        started=true
        onFrame(null,first.encoder)
        video.play().catch(()=>{if(!signal.aborted)video.controls=true})
      }
      if(end>12&&ranges.start(0)<end-10)await update(()=>buffer.remove(0,end-5))
    }
    signal.throwIfAborted()
    packet=await request({action:'streamNext',streamId})
  }
}

// The phone and desktop share only display and input operations.
function mountSurface(host,request,view=true,pad=true){
  host.innerHTML=`<div class="surface">
    <div class="toolLine"><select aria-label="${tr('surface.source')}" id="screenSource">
      <option value="eye">${tr('tools.steamvrMirror')}</option><option value="eyeLeft">${tr('surface.leftEye')}</option><option value="eyeRight">${tr('surface.rightEye')}</option>
      <option value="desktop">${tr('community.desktop')}</option><option value="app">${tr('tools.appWindow')}</option>
    </select>
    ${view?`<button class="blue" id="watch">${tr('app.streaming')}</button><button class="gray" id="oneFrame">${tr('surface.snapshot')}</button>`:''}
    <label><input id="sendInput" type="checkbox"> ${tr('index.controls')}</label>
    <output id="streamRate" hidden></output></div>
    ${view?canStream?qualityMarkup():`<p>${tr('surface.fallback')}</p>`:''}
    <p id="sourceState" hidden></p>
    <p id="screenNote" role="status">${tr('surface.enableControlsToSendInput')}</p>
    ${view?`<div id="monitorView" hidden>
      <video id="streamVideo" hidden muted playsinline aria-label="${tr('surface.headsetScreen')}"></video>
      <img id="streamImage" hidden alt="${tr('surface.headsetScreen')}" draggable="false"></div>`:''}
    ${pad?`<div id="touchField" tabindex="0">${tr('surface.touchpadTapToClick')}</div>
    <div class="toolLine"><button class="gray" data-mouse="1">${tr('surface.click')}</button><button class="gray" data-mouse="3">${tr('surface.rightClick')}</button>
    <button class="gray" data-mouse="4">${tr('surface.scrollUp')}</button><button class="gray" data-mouse="5">${tr('surface.scrollDown')}</button></div>
    <textarea id="typing" rows="3" placeholder="${tr('surface.textForHeadset')}" maxlength="4096"></textarea>
    <div class="toolLine"><button class="blue" id="typeNow">${tr('surface.typeText')}</button><button class="gray" id="putClip">${tr('surface.copyToHeadset')}</button>
    <button class="gray" id="getClip">${tr('surface.readClipboard')}</button></div>
    <div class="toolLine" id="chords"></div>
    <div class="toolLine"><select id="special" aria-label="${tr('surface.key')}"></select><button class="blue" id="sendKey">${tr('surface.send')}</button></div>`:''}
  </div>`
  const get=id=>host.querySelector('#'+id)
  const source=()=>get('screenSource').value
  if(!view)get('screenSource').value='desktop'
  const note=text=>{if(get('screenNote'))get('screenNote').textContent=text}
  const lockQuality=mountQuality(host)
  const surface=host.querySelector('.surface')
  const stage=host.closest('#toolStage')
  function fitVideo(){
    if(!stage||!watching||stopped)return
    const available=stage.getBoundingClientRect().bottom-get('monitorView').getBoundingClientRect().top-stage.scrollTop
    get('streamVideo').style.maxHeight=Math.max(210,Math.floor(available)-18)+'px'
  }
  const observer=stage&&view?new ResizeObserver(fitVideo):null
  if(observer)observer.observe(stage)
  let watching=false,stopped=false,controller
  let serial=-1,frames=[],checks,sourceStatus,streamTimer,epoch=0
  const unavailable=mode=>mode==='desktop'?tr('surface.desktopUnavailableSwitchToKdeMode'):
    mode==='app'?tr('surface.appWindowUnavailableLaunchAnApp'):tr('surface.steamvrMirrorUnavailable')
  function reset(){
    epoch++;frames=[];serial=-1;clearTimeout(streamTimer)
    controller?.abort()
    controller=null
    if(!view||stopped)return
    surface.classList.remove('streamPlaying')
    get('streamVideo').controls=false
    get('monitorView').hidden=true
    get('streamVideo').hidden=get('streamImage').hidden=true
    get('streamRate').hidden=true
    get('streamRate').textContent=''
  }
  function fail(text){
    reset()
    watching=false
    lockQuality(false)
    get('oneFrame').disabled=false
    get('watch').textContent=tr('app.streaming')
    get('monitorView').hidden=true
    note(text)
  }
  async function checkSources(){
    const current=source()
    try{
      const state=await request({action:'sources'})
      if(stopped||!state)return
      sourceStatus=state
      const msg=['desktop','app'].filter(s=>!state[s]).map(unavailable).join(' ')
      get('sourceState').textContent=msg
      get('sourceState').hidden=!msg
      if(current===source()&&state[current]===false&&watching)fail(tr('surface.streamStopped'))
    }catch{}
    finally{if(!stopped)checks=setTimeout(checkSources,8000)}
  }
  async function send(action,params={}){
    if(!get('sendInput').checked){note(tr('surface.enableControlsFirst'));return}
    try{
      const answer=await request({action,source:source(),...params})
      if(!stopped)note(tr('surface.controlsEnabled'))
      return answer
    }catch(e){note(e.message)}
  }
  function startStream(){
    lockQuality(true)
    get('oneFrame').disabled=true
    note(tr('surface.starting'))
    if(!canStream)return capture()
    controller=new AbortController()
    const {signal}=controller
    playSurface(get('streamVideo'),request,source(),signal,(fps,encoder)=>{
      if(signal.aborted)return
      if(fps===null){
        get('monitorView').hidden=get('streamVideo').hidden=false
        surface.classList.add('streamPlaying')
        const video=get('streamVideo')
        const size=video.videoWidth?video.videoWidth+' × '+video.videoHeight:get('stream-width').selectedOptions[0].text
        note(tr('surface.streamActive')+' · '+size+' · '+get('stream-bitrate').selectedOptions[0].text+' · '+encoderName(encoder))
        if(stage)stage.scrollTop=0
        fitVideo()
      }else{
        get('streamRate').hidden=false
        get('streamRate').textContent=fps.toLocaleString(uiLocale,{maximumFractionDigits:1})+' '+tr('surface.fps')
      }
    }).catch(e=>{if(!signal.aborted)fail(e.message||unavailable(source()))})
  }
  async function capture(){
    if(stopped)return
    get('oneFrame').disabled=true
    const before=source(),run=epoch
    try{
      const packet=await request({action:'screen',source:before})
      if(stopped||before!==source()||run!==epoch)return
      if(packet.index!==serial){
        const img=get('streamImage')
        img.src=packet.image
        await img.decode()
        if(stopped||before!==source()||run!==epoch)return
        serial=packet.index;img.hidden=get('monitorView').hidden=false
        frames.push(performance.now())
      }
      const now=performance.now()
      while(frames.length&&now-frames[0]>2500)frames.shift()
      const fps=frames.length>1?(frames.length-1)*1000/(now-frames[0]):0
      get('streamRate').hidden=!watching
      get('streamRate').textContent=fps.toLocaleString(uiLocale,{maximumFractionDigits:1})+` ${tr('surface.fps')}`
      note(watching?tr('surface.streamActive'):tr('surface.snapshotReceived'))
    }catch(e){if(!stopped&&run===epoch)fail(e.message||unavailable(before))}
    finally{
      if(!stopped&&run===epoch){
        if(watching)streamTimer=setTimeout(capture,35)
        else get('oneFrame').disabled=false
      }
    }
  }
  get('sendInput').onchange=e=>note(e.target.checked?tr('surface.controlsEnabled'):tr('surface.inputDisabled'))
  if(view){
    checkSources()
    get('oneFrame').onclick=capture
    get('watch').onclick=()=>{
      reset()
      watching=!watching
      get('watch').textContent=watching?tr('community.stop'):tr('app.streaming')
      if(watching)startStream()
      else{
        lockQuality(false)
        get('oneFrame').disabled=false
        note(tr('surface.streamPaused'))
      }
    }
    get('screenSource').onchange=()=>{
      reset();get('monitorView').hidden=true
      note(sourceStatus?.[source()]===false?tr('surface.selectedSourceCurrentlyUnavailable'):tr('surface.clickStreamingToView'))
      if(watching)startStream()
      else get('oneFrame').disabled=false
    }
    const click=e=>{
      e.preventDefault()
      const media=e.target,r=media.getBoundingClientRect()
      const ratio=(media.videoWidth||media.naturalWidth)/(media.videoHeight||media.naturalHeight)
      if(!ratio)return
      const w=Math.min(r.width,r.height*ratio),h=w/ratio
      const x=(e.clientX-r.left-(r.width-w)/2)/w,y=(e.clientY-r.top-(r.height-h)/2)/h
      if(x>=0&&x<=1&&y>=0&&y<=1)send('pointer',{x,y,button:e.type==='contextmenu'?3:1})
    }
    get('monitorView').onclick=click
    get('monitorView').oncontextmenu=click
  }
  if(pad){
    const touch=get('touchField')
    let last=null,dx=0,dy=0,moved=false,queued=false
    async function move(){
      if(queued||stopped||!(dx||dy))return
      queued=true
      const step={dx:Math.round(dx*2),dy:Math.round(dy*2)}
      dx=dy=0
      await send('pointer',step)
      queued=false
      move()
    }
    touch.onpointerdown=e=>{touch.setPointerCapture(e.pointerId);last=e;moved=false}
    touch.onpointermove=e=>{
      if(!last)return
      dx+=e.clientX-last.clientX;dy+=e.clientY-last.clientY;last=e
      if(Math.abs(dx)+Math.abs(dy)>2){moved=true;move()}
    }
    touch.onpointerup=e=>{last=null;if(!moved)send('pointer',{button:e.button===2?3:1})}
    touch.onpointercancel=()=>{last=null}
    touch.oncontextmenu=e=>e.preventDefault()
    host.querySelectorAll('[data-mouse]').forEach(b=>b.onclick=()=>send('pointer',{button:+b.dataset.mouse}))
    get('typeNow').onclick=()=>send('type',{text:get('typing').value})
    get('putClip').onclick=()=>send('write',{text:get('typing').value})
    get('getClip').onclick=async()=>{const text=await send('read');if(typeof text==='string'&&!stopped)get('typing').value=text}
    const mods={Control_L:'Ctrl',Alt_L:'Alt',Shift_L:'Shift',Super_L:'Super'}
    get('chords').innerHTML=Object.entries(mods).map(([v,n])=>`<label><input type="checkbox" value="${v}"> ${n}</label>`).join('')
    const keys={Return:tr('surface.enter'),Escape:'Esc',Tab:'Tab',space:tr('surface.space'),BackSpace:tr('index.back'),Delete:tr('app.delete'),Up:'↑',Down:'↓',Left:'←',Right:'→',Home:tr('surface.home'),End:tr('surface.end')}
    for(const key of [...'abcdefghijklmnopqrstuvwxyz0123456789',...Array.from({length:12},(_,i)=>'F'+(i+1))])keys[key]=key.toUpperCase()
    for(const [key,name] of Object.entries(keys))get('special').add(new Option(name,key))
    get('special').value='Return'
    get('sendKey').onclick=()=>send('key',{keys:[...get('chords').querySelectorAll('input:checked')].map(i=>i.value).concat(get('special').value)})
  }
  return ()=>{stopped=true;watching=false;observer?.disconnect();clearTimeout(checks);reset()}
}
