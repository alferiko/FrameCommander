'use strict'
// A session continues when another tab is opened. Keep a visible route back
// to the stop controls, including while a local file is being uploaded.
let videoTimer, videoEpoch=0, videoRender=null, videoSession=null
function resetVideoIndicator(){
  clearTimeout(videoTimer)
  videoEpoch++
  videoSession=videoRender=null
  $('toolJobs').hidden=true
}
async function refreshVideo(){
  const epoch=++videoEpoch
  clearTimeout(videoTimer)
  if(!online)return
  try{
    const data=await call('videoState')
    if(epoch!==videoEpoch||!online)return
    const {share,video}=data
    for(const k of ['share','video']){
      if(videoSession?.[k].active&&!data[k].active&&data[k].error)notify(data[k].error,true)
    }
    videoSession=data
    const mark=$('toolJobs'),pc=video.mode==='desktop'
    mark.hidden=!(share.active||video.active)
    mark.textContent='● '+[video.active&&(video.pattern?tr('video.displayTest'):video.pcVr?'PC VR':pc?tr('video.pcScreen'):tr('video.vrVideo')),share.active&&tr('video.broadcast')].filter(Boolean).join(' · ')
    mark.onclick=()=>openTool(video.active?(pc?'desktopVR':'movies'):'share')
    videoRender?.(data)
    if(!mark.hidden)videoTimer=setTimeout(refreshVideo,850)
  }catch(e){
    if(online&&epoch===videoEpoch){
      if(!videoSession)report(e)
      if(videoSession?.video.active||videoSession?.share.active)videoTimer=setTimeout(refreshVideo,1800)
    }
  }
}
function followVideo(ctx,render){
  videoRender=render
  ctx.onExit(()=>{if(videoRender===render)videoRender=null})
  return refreshVideo()
}
async function videoTask(btn,fn){
  if(btn.disabled)return
  btn.disabled=true
  try{await fn()}catch(e){report(e)}
  finally{btn.disabled=false;await refreshVideo()}
}
function videoCommand(action,params={}){return call('headsetVideo',{action,...params})}
async function broadcastPage(ctx){
  ctx.html(`<section class="panel videoPanel">
    <h2>${tr('video.headsetVideoAndAudio')}</h2>
    <div class="toolLine"><select id="shareSource" aria-label="${tr('video.broadcastSource')}">
      <option value="eye">${tr('tools.steamvrMirror')}</option><option value="eyeLeft">${tr('surface.leftEye')}</option><option value="eyeRight">${tr('surface.rightEye')}</option>
      <option value="desktop">${tr('community.desktop')}</option><option value="app">${tr('tools.appWindow')}</option></select>
      <button id="goLive" class="blue">${tr('video.startStreaming')}</button>
      <button id="endLive" class="gray" hidden>${tr('community.stop')}</button>
      <output id="shareStatus" role="status">${tr('video.preparing')}</output></div>
    ${qualityMarkup()}
    <p>${tr('video.theStreamIsAvailableOnlyOn')}</p>
    </section>
    <div class="videoCards"><section class="panel"><h2>OBS Studio</h2>
      <p>${tr('video.addAMediaSourceToYour')}</p>
      <small>${tr('video.theUrlChangesEachTimeYou')}</small>
      <button class="gray" id="obsAddress" disabled>${tr('video.copyObsUrl')}</button></section>
    <section class="panel"><h2>Discord</h2>
      <p>${tr('video.openTheBroadcastWindowAndClick')}</p>
      <small>${tr('video.chooseTheChannelAndViewersIn')}</small>
      <button class="gray" id="shareWindow" disabled>${tr('video.openBroadcastWindow')}</button></section></div>`)
  const lockQuality=mountQuality($('work'))
  let starting=false
  const run=(id,action)=>$(id).onclick=()=>videoTask($(id),async()=>{
    if(action==='start'){
      starting=true
      lockQuality(true)
      $('shareStatus').textContent=tr('video.waitingForAudioAndVideo')
      $('shareSource').disabled=true
    }
    try{
      await call('broadcast',{action,source:$('shareSource').value,...(action==='start'?{quality:streamQuality}:{})})
      if(action==='copy')notify(tr('video.streamUrlCopied'))
    }finally{starting=false}
  })
  run('goLive','start');run('endLive','stop');run('obsAddress','copy');run('shareWindow','viewer')
  await followVideo(ctx,({share:s})=>{
    if(starting)return
    lockQuality(!!s.active,s.active&&s.quality?s.quality:streamQuality)
    $('shareSource').disabled=$('goLive').hidden=!!s.active
    if(s.active)$('shareSource').value=s.source
    $('obsAddress').disabled=$('shareWindow').disabled=$('endLive').hidden=!s.active
    $('shareStatus').textContent=s.active?`${tr('video.liveConnections')} `+s.viewers+(s.encoder?' · '+encoderName(s.encoder):''):s.error||tr('video.offAir')
  })
}

function clockVideo(seconds){
  return Math.floor(seconds/60)+':'+String(seconds%60).padStart(2,'0')
}
async function panoramaPage(ctx){
  const pc=toolPage==='desktopVR'
  const choices=pc?await videoCommand('displays'):await videoCommand('chosen')
  if(!ctx.live())return
  const desktop=`<h2>${tr('video.castScreenToHeadset')}</h2>
      <div class="toolLine"><select id="sendDisplay" aria-label="${tr('video.selectAScreen')}">${pc?choices.map(d=>'<option value="'+esc(d.id)+'">'+esc(d.name)+'</option>').join(''):''}</select></div>
      <p>${tr('video.theSteamosWindowWillShowThe')}</p>`
  const receiver=`<section class="panel videoPanel"><h2>${tr('video.miracastViaWindows')}</h2>
      <p>${tr('video.openWirelessDisplayOnThisPc')}</p>
      <p>${tr('video.moveTheReceiverWindowToThe')}</p>
      <div class="toolLine"><button class="blue" id="receiver">${tr('video.openReceiver')}</button>
        <button class="gray" id="receiverSettings">${tr('video.projectingToThisPc')}</button>
        <button class="gray" id="receiverInstall">${tr('video.windowsFeatures')}</button></div>
      <p id="receiverNote" hidden role="status"></p></section>`
  const movie=`<h2>${tr('video.panoramicPlayer')}</h2>
      <div class="toolLine"><select id="movieSource" aria-label="${tr('video.fileLocation')}"><option value="upload">${tr('video.onPc')}</option><option value="file">${tr('community.onHeadset')}</option></select>
      <button id="pickMovie" class="gray">${tr('video.chooseVideo')}</button><span class="fill" id="movieName">${!pc&&choices?esc(choices):tr('video.noFileSelected')}</span>
      <input id="remoteMovie" class="fill" placeholder="${esc(home||'/home/steamos')}/Videos/film.mp4" aria-label="${tr('video.videoPathOnHeadset')}" hidden></div>
      <div class="toolLine"><select id="movieAngle" aria-label="${tr('video.projection')}"><option value="360">VR360</option><option value="180">VR180</option></select>
      <select id="movieLayout" aria-label="${tr('video.sourceVideoLayout')}"><option value="mono">${tr('video.mono')}</option><option value="sbs">${tr('video.sideBySideSbs')}</option><option value="tb">${tr('video.topAndBottomTb')}</option></select>
      <select id="movieFov" aria-label="${tr('video.fieldOfView')}"><option value="70">${tr('video.70FieldOfView')}</option><option value="90" selected>${tr('video.90FieldOfView')}</option><option value="110">${tr('video.110FieldOfView')}</option></select>
      <label><input id="movieAudio" type="checkbox" checked> ${tr('video.audio')}</label></div>
      <p>${tr('video.supportsEquirectangularMp4MovMkvAnd')}</p>`
  const controls=`<section class="panel videoPanel"><h2>${tr('video.viewDirection')}</h2>
      <div class="toolLine" id="panControls">
      ${[['l',`← ${tr('video.left')}`],['r',tr('video.right')],['u',tr('video.up')],['d',tr('video.down')],['c',tr('video.center')]].map(([key,title])=>'<button class="gray" data-look="'+key+'">'+title+'</button>').join('')}
      <output id="movieDirection"></output></div>
      <p>${tr('video.useTheButtonsOrArrowKeys')}</p></section>`
  ctx.html(`<section class="panel videoPanel"><div id="videoSetup">${pc?desktop:movie}</div>
    <div class="toolLine"><button class="blue" id="openVideo">${pc?tr('video.showInHeadset'):tr('video.playOnHeadset')}</button>
    <button class="gray" id="webVideo">${tr('video.openInPcVr')}</button>
    ${pc?`<button class="gray" id="testDisplay" title="${tr('video.showColorBarsFor15Seconds')}">${tr('video.testDisplay')}</button>`:''}
    <button class="gray" id="haltVideo" hidden>${tr('community.stop')}</button>
    <button class="gray" id="pauseVideo" hidden>${tr('index.pause')}</button>
    <button class="gray" data-look="&lt;" hidden>−${tr('video.15S')}</button><button class="gray" data-look="&gt;" hidden>+${tr('video.15S')}</button>
    <output id="videoStatus" role="status"></output></div>
    <progress id="movieProgress" max="100" value="0" hidden></progress>
    <small>${pc?tr('video.displaysColorBarsOnYourHeadset'):tr('video.headsetPlaybackOpensAnFfplayWindow')}</small>
    <small id="webVideoNote"><b>PC VR</b> ${tr('video.connectTheHeadsetToThePc')} ${pc?tr('video.chooseAWindowOrMonitorIn'):tr('video.forPcVideosClickWatch')}, ${tr('video.thenEnterVrRequiresWebxrAnd')} ${pc?'':tr('video.stereoAndHeadTrackingAreAvailable')}</small>
    </section>${pc?receiver:controls}`)
  if(pc){
    $('testDisplay').onclick=()=>videoTask($('testDisplay'),()=>videoCommand('pattern',{source:'desktop',angle:360,stereo:'mono',fov:90,sound:false}))
    for(const id of ['receiver','receiverSettings','receiverInstall']){
      $(id).onclick=()=>videoTask($(id),async()=>{
        const ok=await videoCommand(id)
        if(!ctx.live()||id!=='receiver')return
        $('receiverNote').hidden=ok
        $('receiverNote').textContent=tr('video.receiverMissingInWindowsFeaturesClick')
      })
    }
  }else{
    $('movieSource').onchange=()=>{
      const remote=$('movieSource').value==='file'
      $('remoteMovie').hidden=!remote
      $('pickMovie').hidden=$('movieName').hidden=remote
      $('webVideo').hidden=$('webVideoNote').hidden=remote
    }
    $('pickMovie').onclick=()=>videoTask($('pickMovie'),async()=>{
      const file=await videoCommand('pick')
      if(file&&ctx.live())$('movieName').textContent=file
    })
    for(const b of all('[data-look]'))b.onclick=()=>videoTask(b,()=>videoCommand('control',{key:b.dataset.look}))
    $('pauseVideo').onclick=()=>videoTask($('pauseVideo'),()=>videoCommand('control',{key:videoSession?.video.paused?'s':'p'}))
    ctx.listen(document,'keydown',e=>{
      if(e.altKey||e.ctrlKey||e.repeat||$('dialog').open||$('copyProgress').open||e.target.matches('input,textarea,select'))return
      const key={ArrowLeft:'l',ArrowRight:'r',ArrowUp:'u',ArrowDown:'d'}[e.key]
      const b=key&&document.querySelector('[data-look="'+key+'"]')
      if(b&&!b.disabled){e.preventDefault();b.click()}
    })
  }
  for(const id of ['openVideo','webVideo'])$(id).onclick=()=>videoTask($(id),async()=>{
    const opts=pc?{source:'desktop',display:$('sendDisplay')?.value||'',angle:360,stereo:'mono',fov:90,sound:false}:
      {source:$('movieSource').value,remote:$('remoteMovie').value.trim(),angle:+$('movieAngle').value,stereo:$('movieLayout').value,
       fov:+$('movieFov').value,sound:$('movieAudio').checked}
    if(id==='webVideo')return videoCommand('web',opts)
    if(pc&&!await dialog(tr('video.showPcScreenInHeadset'),esc($('sendDisplay').selectedOptions[0].textContent)+
       `\n\n${tr('video.theEntireMonitorWillBeVisible')}`,tr('video.startCasting')))return
    if(ctx.live())await videoCommand('start',opts)
  })
  $('haltVideo').onclick=()=>videoTask($('haltVideo'),()=>videoCommand('stop'))
  await followVideo(ctx,({video:v})=>{
    const own=!!v.mode&&pc===(v.mode==='desktop'),running=v.active&&own
    const ready=running&&!pc&&v.playing
    $('openVideo').hidden=!!v.active
    if(pc)$('testDisplay').hidden=!!v.active
    $('webVideo').hidden=!!v.active||(!pc&&$('movieSource').value==='file')
    $('haltVideo').hidden=!v.active
    $('pauseVideo').hidden=!ready
    $('pauseVideo').textContent=v.paused?tr('app.resume'):tr('index.pause')
    all('#videoSetup input,#videoSetup button,#videoSetup select').forEach(el=>el.disabled=!!v.active)
    all('[data-look]').forEach(el=>{
      el.disabled=!ready||v.paused
      if('<>'.includes(el.dataset.look))el.hidden=!ready||!v.duration
    })
    $('movieProgress').hidden=!running||v.mode!=='upload'||v.playing||v.pcVr
    $('movieProgress').value=v.progress||0
    if(!pc)$('movieDirection').textContent=ready?`${tr('video.rotation')} `+v.yaw+`${tr('video.tilt')} `+v.pitch+'°':''
    $('videoStatus').textContent=own?v.error||v.status+(ready&&v.duration?' · '+clockVideo(v.position)+' / '+clockVideo(v.duration):''):
      v.active?(pc?tr('video.videoOpenOnHeadset'):tr('video.castingPcScreen')):''
  })
}
