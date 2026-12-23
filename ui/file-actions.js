'use strict'

// File copies own this modal until the native task (including temporary-file cleanup) settles.
// A name conflict opens a second dialog above it, without unlocking the underlying window.
let estimateCopy,copyIdleTimer
function displayCopyRate(sample){
  const rate=sample?.rate
  $('copySpeed').textContent=rate==null?'—':size(rate?Math.max(1,Math.round(rate)):0)+tr('files.perSecond')
  $('copyRemaining').textContent=copyDuration(sample?.seconds)
}
function watchCopyIdle(){
  clearTimeout(copyIdleTimer)
  copyIdleTimer=setTimeout(()=>displayCopyRate({rate:0}),4000)
}
function beginCopy(upload,args){
  estimateCopy=copyEstimator()
  displayCopyRate(null)
  hideFilePeek()
  hideDescription()
  $('menu').hidden=true
  $('copyHeading').textContent=tr(upload?'files.uploading':'files.downloading')
  $('copyDestination').title=$('copyDestination').textContent=upload?args.remotePath:args.localPath
  $('copyCurrent').title=$('copyCurrent').textContent=tr('app.preparingFiles')
  $('copyBar').removeAttribute('value')
  $('copyPercent').textContent=''
  $('copyAmount').textContent=tr('app.selected')+' '+(args.names??args.paths).length
  $('abortCopy').disabled=false
  $('copyProgress').showModal()
}
function showCopyProgress(progress){
  const {current,done,total}=progress
  if(!$('copyProgress').open||$('abortCopy').disabled)return
  const name=fileLeaf(current)
  $('copyCurrent').textContent=name||tr('files.processing')
  $('copyCurrent').title=current
  // The byte count includes skipped files. Only the final server reply confirms a successful copy.
  if(total>0){
    const sample=estimateCopy(progress)
    displayCopyRate(sample)
    if(done<total&&!$('copyConflict').open)watchCopyIdle()
    else clearTimeout(copyIdleTimer)
    const percent=Math.min(100,100*done/total)
    $('copyBar').value=percent
    $('copyPercent').textContent=Math.floor(percent)+' %'
    $('copyAmount').textContent=tr('files.processed')+' '+size(done)+' '+tr('app.of')+' '+size(total)
  }
}
function markCopyStopping(){
  clearTimeout(copyIdleTimer)
  $('copySpeed').textContent=$('copyRemaining').textContent='—'
  $('abortCopy').disabled=true
  $('copyAmount').textContent=tr('files.stopping')
}
$('copyProgress').oncancel=e=>e.preventDefault()
$('abortCopy').onclick=async()=>{
  if(!$('copyProgress').open||$('abortCopy').disabled||$('copyConflict').open)return
  markCopyStopping()
  try{await call('cancel')}
  catch(error){
    if(!$('copyProgress').open)return
    $('abortCopy').disabled=false
    $('copyAmount').textContent=error.message
  }
}

// A drag keeps its selection in this window. Only an opaque ID goes on the system dragboard.
function canCopyBetweenPanes(){
  return active==='files' && online && !busy && !inspecting && !$('dialog').open && !$('copyConflict').open &&
    panes.local.ready && panes.remote.ready && panes.local.path!=='::'
}
async function copyBetweenPanes(source,names=[...panes[source].selected],destination=null){
  if(!canCopyBetweenPanes() || !names.length)return
  const upload=source==='local'
  await transfer('copy',{upload,names,localPath:upload?panes.local.path:destination??panes.local.path,
    remotePath:upload?destination??panes.remote.path:panes.remote.path})
}

{
  const area=$('panes'),type='application/x-frame-commander-selection'
  let drag=null,highlight=null
  function mark(target){
    if(highlight?.panel===target?.panel&&highlight?.folder===target?.folder)return
    if(highlight){
      highlight.panel.classList.remove('copyTarget')
      highlight.folder?.classList.remove('intoFolder')
      highlight.foot.classList.remove('copyDestination')
      highlight.foot.removeAttribute('data-destination')
    }
    highlight=target
    if(!target)return
    target.panel.classList.add('copyTarget')
    target.folder?.classList.add('intoFolder')
    target.foot.classList.add('copyDestination')
    target.foot.dataset.destination=tr('files.copyTo')+' '+target.path
  }
  function finish(){
    mark(null)
    drag=null
  }
  function destination(e){
    if(!drag||!canCopyBetweenPanes()||!e.dataTransfer.types.includes(type))return null
    if(drag.from!==panes[drag.side]||drag.from.version!==drag.version||
        drag.to!==panes[drag.other]||drag.to.version!==drag.toVersion)return null
    const panel=e.target.closest('.pane')
    if(panel?.dataset.side!==drag.other)return null
    const el=e.target.closest('.frow')
    const row=el&&drag.to.visible[Number(el.dataset.index)]
    if(row?.link)return null
    const folder=row?.dir?el:null
    return {panel,folder,foot:$(drag.other+'Foot'),path:folder?paneChild(drag.other,row):drag.to.path}
  }
  area.addEventListener('dragstart',e=>{
    const row=e.target.closest('.frow')
    if(!row)return
    const side=row.closest('.pane').dataset.side,from=panes[side],index=Number(row.dataset.index)
    const item=from.visible[index]
    if(!canCopyBetweenPanes()||!item||item.link){e.preventDefault();return}
    hideFilePeek()
    if(!from.selected.has(item.name))selectRow(side,index,e.ctrlKey,e.shiftKey)
    const other=side==='local'?'remote':'local',to=panes[other]
    drag={id:crypto.randomUUID(),side,other,from,to,version:from.version,toVersion:to.version,names:[...from.selected]}
    e.dataTransfer.effectAllowed='copy'
    e.dataTransfer.setData(type,drag.id)
  })
  area.addEventListener('dragover',e=>{
    if(!drag)return
    e.preventDefault()
    e.stopPropagation()
    const target=destination(e)
    e.dataTransfer.dropEffect=target?'copy':'none'
    mark(target)
  })
  area.addEventListener('dragleave',e=>{
    if(!area.contains(e.relatedTarget))mark(null)
  })
  area.addEventListener('drop',e=>{
    if(!drag)return
    e.preventDefault()
    e.stopPropagation()
    const target=destination(e),{id,side,names}=drag
    finish()
    if(target&&e.dataTransfer.getData(type)===id)
      copyBetweenPanes(side,names,target.path).catch(report)
  })
  document.addEventListener('dragend',finish)
  document.addEventListener('drop',finish)
  document.addEventListener('keydown',e=>{if(e.key==='Escape')finish()})
}


async function editRemoteAccess(){
  const p=panes.remote,version=p.version
  const file=p.visible?.find(row=>p.selected.has(row.name))
  if(!file||file.link||$('remoteAccess').disabled||$('dialog').open||busy)return
  const current=()=>online&&active==='files'&&panes.remote===p&&p.version===version&&
    p.selected.size===1&&p.selected.has(file.name)
  const target={path:p.path,file}
  hideFilePeek()
  busy=true
  sync()
  let info
  try{info=await call('fileAccess',target)}
  finally{busy=false;sync()}
  if(!current()||$('dialog').open)return

  const classes=[tr('files.owner'),tr('files.group'),tr('files.others')]
  const rights=[tr('files.read'),tr('files.write'),tr('files.execute')]
  const tick=(bit,label)=>'<input type="checkbox" data-perm="'+bit+'" aria-label="'+esc(label)+'">'
  const matrix=classes.map((name,i)=>'<tr><th scope="row">'+esc(name)+'</th>'+
    rights.map((right,j)=>'<td><label>'+tick(1<<(8-3*i-j),name+' · '+right)+'</label></td>').join('')+'</tr>').join('')
  const saved=getDevice().canUsePassword
  const box=$('dialog')
  const done=dialog(tr('files.access'),
    '<div class="accessEditor" id="accessEditor">'+
    '<div class="accessPath">'+icon(file.dir?'folder':'file')+'<span>'+esc(paneChild('remote',file))+'</span></div>'+
    (file.dir?'<small>'+tr('files.folderOnly')+'</small>':'')+
    '<div class="accessMode"><label for="accessMode">'+tr('files.mode')+'</label>'+
    '<input id="accessMode" spellcheck="false" inputmode="numeric" autocomplete="off">'+
    '<output id="accessSymbol" for="accessMode"></output></div>'+
    '<table><thead><tr><th></th>'+rights.map(r=>'<th scope="col">'+esc(r)+'</th>').join('')+'</tr></thead><tbody>'+matrix+'</tbody></table>'+
    '<div class="accessSpecial">'+['SetUID','SetGID','Sticky'].map((name,i)=>
      '<label class="check">'+tick(1<<(11-i),name)+name+'</label>').join('')+'</div>'+
    '<div class="accessNames"><label>'+tr('files.owner')+' <small>UID '+esc(info.uid)+'</small>'+
      '<input id="accessOwner" maxlength="256" placeholder="'+tr('files.nameOrUid')+'" autocomplete="off" spellcheck="false"></label>'+
      '<label>'+tr('files.group')+' <small>GID '+esc(info.gid)+'</small>'+
      '<input id="accessGroup" maxlength="256" placeholder="'+tr('files.nameOrGid')+'" autocomplete="off" spellcheck="false"></label></div>'+
    '<small>'+tr('files.identityHint')+'</small>'+
    '<label class="check accessElevation"><input type="checkbox" id="accessSudo">'+tr('files.sudo')+'</label>'+
    '<div id="accessLogin" hidden>'+
    (saved?'<label class="check"><input type="checkbox" id="accessSaved" checked>'+tr('files.savedPassword')+'</label>':'')+
    '<label id="accessPasswordLine">'+tr('controls.steamosPassword')+
    '<input type="password" id="accessPassword" autocomplete="off" maxlength="512"></label></div>'+
    '<div class="accessWarning" id="accessWarning" hidden></div></div>'+
    '<div id="accessError" role="alert" hidden></div>',tr('controls.apply'))
  const editor=$('accessEditor'),mode=$('accessMode'),owner=$('accessOwner'),group=$('accessGroup')
  const sudo=$('accessSudo'),password=$('accessPassword'),useSaved=$('accessSaved')
  const apply=box.querySelector('[value=yes]'),cancel=box.querySelector('[value=no]')
  const bits=all('#accessEditor [data-perm]'),error=$('accessError')
  owner.value=info.owner
  group.value=info.group
  mode.value=info.mode
  function update(){
    const valid=/^[0-7]{3,4}$/.test(mode.value)
    const value=valid?parseInt(mode.value,8):0
    mode.setAttribute('aria-invalid',!valid)
    if(valid)for(const bit of bits)bit.checked=!!(value&Number(bit.dataset.perm))
    const text=Array.from('rwxrwxrwx',(char,i)=>(value&(1<<(8-i)))?char:'-')
    for(let i=0;i<3;i++)if(value&(1<<(11-i))){
      const n=3*i+2,letter=i===2?'t':'s'
      text[n]=text[n]==='x'?letter:letter.toUpperCase()
    }
    $('accessSymbol').textContent=valid?text.join(''):'—'
    $('accessLogin').hidden=!sudo.checked
    $('accessPasswordLine').hidden=!!useSaved?.checked
    if(!sudo.checked||useSaved?.checked)password.value=''
    const namesChanged=owner.value.trim()!==info.owner||group.value.trim()!==info.group
    const modeChanged=mode.value.padStart(4,'0')!==info.mode
    const invalid=!valid?tr('files.badMode'):!owner.value.trim()?tr('files.unknownOwner'):
      !group.value.trim()?tr('files.unknownGroup'):namesChanged&&modeChanged&&(value&0o6000)?tr('files.separateChanges'):''
    const warning=invalid||((value&0o6000)&&modeChanged?tr('files.specialWarning'):namesChanged?tr('files.ownerWarning'):'')
    $('accessWarning').textContent=warning
    $('accessWarning').hidden=!warning
    apply.disabled=!!invalid||!namesChanged&&!modeChanged
  }
  editor.oninput=e=>{
    if(e.target.matches('[data-perm]'))
      mode.value=bits.reduce((n,bit)=>bit.checked?n|Number(bit.dataset.perm):n,0).toString(8).padStart(4,'0')
    error.hidden=true
    update()
  }
  update()
  mode.focus()
  mode.select()
  let pending=false
  box.oncancel=e=>{if(pending)e.preventDefault()}
  apply.onclick=async()=>{
    if(pending||apply.disabled||busy||!current())return
    const args={...target,revision:info.revision,mode:mode.value,owner:owner.value.trim(),group:group.value.trim(),
      sudo:sudo.checked,saved:sudo.checked&&!!useSaved?.checked,password:sudo.checked?password.value:''}
    password.value=''
    pending=busy=editor.inert=apply.disabled=cancel.disabled=true
    sync()
    try{
      const changed=await call('setFileAccess',args)
      box.close('yes')
      notify(tr('files.applied')+' · '+changed.mode+' · '+changed.owner+' / '+changed.group)
    }catch(e){
      error.textContent=e.message
      error.hidden=false
      error.scrollIntoView({block:'nearest'})
    }finally{
      args.password=''
      pending=busy=editor.inert=apply.disabled=cancel.disabled=false
      sync()
    }
  }
  await done
  password.value=''
  box.oncancel=null
  if(current())$('remoteList').focus({preventScroll:true})
}
