'use strict'

const speedTest=(()=>{
  const box=$('speedTest'), size=$('speedSize'), rounds=$('speedRounds'), units=$('speedUnits')
  const seconds=$('speedSeconds'), streams=$('speedStreams')
  const filesButton=$('speedFiles'), networkButton=$('speedNetwork')
  let network=false, otherRounds='1', otherUnits='bits'
  const start=$('speedStart'), stop=$('speedStop'), bar=$('speedBar'), password=$('speedSecret')
  const titles={usb:'USB-C',wifi:'Wi-Fi',direct:tr('app.valveAdapter')}
  const number=new Intl.NumberFormat(uiLocale,{maximumFractionDigits:1,minimumFractionDigits:1})
  const value=n=>number.format(units.value==='bits'?n*8.388608:n)
  const unit=()=>units.selectedOptions[0].text
  let rows=[], activeTest=false, scan=0, stopping=false, live=0
  const selected=()=>rows.filter(r=>r.checkbox.checked)
  const count=()=>rows.reduce((n,r)=>n+r.samples.length,0)
  const total=()=>selected().length*Number(rounds.value)
  function status(text,error=false){
    $('speedState').textContent=text
    $('speedState').classList.toggle('failed',error)
  }
  const median=a=>(a[Math.floor(a.length/2)]+a[Math.floor((a.length-1)/2)])/2
  function ping(samples,key){
    const idle=key==='idlePing'
    const probes=samples.map(s=>s[key]).filter(Boolean)
    const times=probes.flatMap(p=>p.ms).sort((a,b)=>a-b)
    const missed=probes.reduce((n,p)=>n+p.missed,0), sent=missed+times.length
    const ms=n=>number.format(n)+' '+tr('speed.ms')
    const badge=document.createElement('span')
    badge.className='speedPing'
    if(!sent){
      badge.textContent=idle?'—':tr('speed.ping')+' —'
      badge.title=tr('speed.unavailable')
      return badge
    }
    const typical=times.length?ms(median(times)):tr('speed.noReply')
    const tail=times.length?'p95 '+ms(times[Math.ceil(times.length*.95)-1]):''
    const lost=tr('speed.missing')+' '+missed+'/'+sent
    const detail=[tr('speed.medianPing')+' '+typical,tail,lost].filter(Boolean).join(' · ')
    badge.title=detail
    badge.tabIndex=0
    badge.setAttribute('aria-label',detail)
    const label=document.createElement(idle?'b':'span')
    label.textContent=(idle?'':tr('speed.ping')+' ')+typical
    badge.append(label)
    if(idle&&tail){
      const line=document.createElement('small')
      line.textContent=tail
      badge.append(line)
    }
    if(missed){
      const warning=document.createElement('span')
      warning.className='speedMissed'
      warning.textContent=missed+'/'+sent
      badge.append(warning)
    }
    return badge
  }
  function render(){
    // Both columns use the same scale. Only verified round trips enter the median.
    for(const r of rows)r.node.querySelector('.idle').replaceChildren(ping(r.samples,'idlePing'))
    const cells=rows.flatMap(r=>['upload','download'].map(key=>{
      const values=r.samples.map(s=>s[key]).sort((a,b)=>a-b)
      return {node:r.node.querySelector('.'+key),median:values.length?median(values):0,values,key,samples:r.samples}
    }))
    const peak=Math.max(0,...cells.map(c=>c.median))
    for(const {node,median,values,key,samples} of cells){
      node.replaceChildren()
      if(!values.length){node.textContent='—';continue}
      const reading=document.createElement('b'), range=document.createElement('small')
      reading.textContent=value(median)+' '+unit()
      if(values.length>1)range.textContent=value(values[0])+' – '+value(values.at(-1))
      const line=document.createElement('i')
      line.style.width=(100*median/peak)+'%'
      node.append(reading,range,line,ping(samples,key+'Ping'))
    }
    if(!$('speedNow').classList.contains('verified'))$('speedNow').textContent=live?value(live)+' '+unit():''
  }
  function controls(){
    filesButton.disabled=networkButton.disabled=streams.disabled=seconds.disabled=activeTest
    size.disabled=rounds.disabled=password.disabled=$('speedRefresh').disabled=activeTest
    for(const r of rows)r.checkbox.disabled=activeTest||!r.peer
    start.hidden=$('speedClose').hidden=activeTest
    stop.hidden=!activeTest
    start.disabled=!online||!total()||(!password.value&&!$('speedAuth').hidden&&!getDevice().keyPath)
  }
  function configure(){
    if(activeTest)return
    for(const r of rows){
      r.samples=[]
      r.node.classList.remove('failed','active')
      r.node.classList.toggle('off',!r.checkbox.checked)
      r.note.textContent=r.peer||tr('speed.unavailable')
    }
    bar.hidden=true
    $('speedNow').classList.remove('verified')
    start.textContent=tr('speed.start')
    controls()
    render()
    if(!total())status(tr(rows.some(r=>r.peer)?'speed.select':'speed.none'))
    else if(start.disabled)status(tr('speed.needLogin'))
    else if(network)status(tr('speed.time')+' · '+(2*seconds.value*total()).toLocaleString(uiLocale)+' '+tr('speed.sec'))
    else status(tr('speed.volume')+' · '+(2*size.value*total()).toLocaleString(uiLocale)+' '+tr('format.mib'))
    $('speedNote').textContent=total()?tr('speed.load'):''
  }
  function switchMode(tcp){
    if(activeTest||tcp===network)return
    network=tcp
    filesButton.setAttribute('aria-pressed',String(!tcp))
    networkButton.setAttribute('aria-pressed',String(tcp))
    $('speedFileOption').hidden=tcp
    $('speedTimeOption').hidden=$('speedStreamsOption').hidden=!tcp
    $('speedHint').textContent=tr(tcp?'speed.networkHint':'speed.hint')
    const previous={rounds:rounds.value,units:units.value}
    rounds.value=otherRounds
    units.value=otherUnits
    otherRounds=previous.rounds
    otherUnits=previous.units
    configure()
  }
  async function discover(){
    const id=++scan
    rows=[]
    $('speedRows').replaceChildren()
    configure()
    $('speedRefresh').disabled=true
    status(tr('speed.scan'))
    try{
      const routes=await call('speedRoutes')
      if(id!==scan||!box.open)return
      rows=routes.map(({mode,peer})=>{
        const node=document.createElement('div')
        node.className='speedGrid speedRow'
        node.dataset.path=mode
        node.innerHTML='<label class="check"><input type="checkbox">'+icon(mode==='usb'?'plug':'wifi')+
          '<span><b>'+esc(titles[mode])+'</b><small></small></span></label>'+
          '<div class="idle"></div><div class="upload"></div><div class="download"></div>'
        const checkbox=node.querySelector('input'), note=node.querySelector('small')
        checkbox.checked=!!peer
        checkbox.onchange=configure
        $('speedRows').append(node)
        return {node,mode,peer,checkbox,note,samples:[]}
      })
      configure()
    }catch(e){if(id===scan)status(e.message,true)}
    finally{if(id===scan)$('speedRefresh').disabled=false}
  }
  function open(){
    checkSwitch()
    if(!online)return notify(tr('controls.connectYourHeadsetFirst'))
    if(box.open)return
    const profile=getDevice()
    $('speedAuth').hidden=!!profile.canUsePassword&&!profile.keyPath
    $('speedAuth').querySelector('span').textContent=tr(profile.keyPath?'tools.keyPassphraseIfRequired':'index.password')
    box.showModal()
    discover()
  }
  function progress(p){
    if(!activeTest)return
    const row=rows.find(r=>r.mode===p.mode)
    for(const r of rows)r.node.classList.toggle('active',row===r)
    live=0
    let fraction=0
    if(p.phase==='failed'){
      row.node.classList.add('failed')
      row.note.textContent=p.error||tr('speed.failed')
    }else if(p.phase==='ready'){
      row.peer=row.note.textContent=p.peer
    }else if(p.sample){
      row.samples.push(p.sample)
      row.note.textContent=row.peer+' · '+row.samples.length+'/'+rounds.value
    }else if(!stopping){
      const prefix=row?titles[p.mode]+' · ':''
      if(!p.round)status(prefix+tr(p.phase==='prepare'?'speed.prepare':'speed.connect'))
      else if(p.phase==='idlePing')status(prefix+tr('speed.run')+' '+p.round+'/'+rounds.value+' · '+tr('speed.idlePing'))
      else{
        const up=p.phase==='upload', down=p.phase==='download'
        const label=tr(up?'speed.toFrame':down?'speed.toPc':'speed.check')
        status(prefix+tr('speed.run')+' '+p.round+'/'+rounds.value+' · '+label)
        const base=down||p.phase==='checkDownload' ? 0.5 : 0
        const ratio=network?p.seconds/seconds.value:p.done/(size.value*1048576)
        fraction=base+(up||down?Math.min(1,ratio||0):1)/2
        if(p.seconds>0)live=p.done/1048576/p.seconds
      }
    }
    const skipped=rows.filter(r=>r.node.classList.contains('failed')).reduce((n,r)=>n+Number(rounds.value)-r.samples.length,0)
    bar.value=(count()+skipped+fraction)/total()
    if(p.sample)render()
    else $('speedNow').textContent=live?value(live)+' '+unit():''
  }
  async function run(){
    if(activeTest||start.disabled)return
    checkSwitch()
    configure()
    const options=network?{seconds:Number(seconds.value),streams:Number(streams.value)}:{size:Number(size.value)}
    const work={network,...options,rounds:Number(rounds.value),modes:selected().map(r=>r.mode),secret:password.value}
    password.value=''
    busy=activeTest=true
    stopping=stop.disabled=false
    sync()
    controls()
    bar.hidden=false
    bar.value=0
    status(tr(network?'speed.networkReady':'speed.prepare'))
    stop.focus()
    try{
      const task=call('speedTest',work)
      work.secret=''
      await task
      status(tr(count()===total()?'speed.result':'speed.partial'),count()!==total())
    }catch(e){
      status(e.canceled?tr('speed.stopped'):e.message,!e.canceled)
    }finally{
      busy=activeTest=false
      for(const row of rows)row.node.classList.remove('active')
      live=0
      render()
      if(count()){
        $('speedNow').textContent=tr(network?'speed.networkChecked':'speed.verified')+' · '+count()+'/'+total()
        $('speedNow').classList.add('verified')
      }
      $('speedNote').textContent=count()?tr(rounds.value==='1'?'speed.single':'speed.median')+' '+tr('speed.pingHint'):''
      bar.hidden=true
      start.textContent=tr('speed.again')
      controls()
      sync()
      $('speedClose').focus()
    }
  }
  stop.onclick=()=>{
    stopping=stop.disabled=true
    status(tr(network?'speed.tcpStopping':'speed.stopping'))
    call('cancel').catch(e=>{stopping=stop.disabled=false;status(e.message,true)})
  }
  start.onclick=()=>run().catch(report)
  password.oninput=()=>{if(rows.some(r=>r.samples.length))controls();else configure()}
  filesButton.onclick=()=>switchMode(false)
  networkButton.onclick=()=>switchMode(true)
  size.onchange=rounds.onchange=seconds.onchange=streams.onchange=configure
  units.onchange=render
  $('speedRefresh').onclick=discover
  $('speedClose').onclick=()=>box.close()
  box.oncancel=e=>{if(activeTest)e.preventDefault()}
  box.onclose=()=>{scan++;password.value=''}
  box.onclick=e=>{
    if(e.target!==box||activeTest)return
    const b=box.getBoundingClientRect()
    if(e.clientX<b.left||e.clientX>=b.right||e.clientY<b.top||e.clientY>=b.bottom)box.close()
  }
  return {open,progress}
})()
