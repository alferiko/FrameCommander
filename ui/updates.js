let releasePending=false
async function checkCommanderUpdates(background=false) {
  if(releasePending || $('dialog').open)return
  releasePending=true
  try {
    if(!background)notify(tr('release.checking'))
    const info=await call('checkRelease')
    if(background){
      if(info.newer)notify(tr('release.new')+' · '+info.version,false,null,
        {label:tr('release.title'),run:()=>checkCommanderUpdates()})
      return
    }
    $('toast').hidden=true
    if($('dialog').open)return
    const link='<a href="'+esc(info.page)+'" target="_blank" rel="noopener noreferrer">'+esc(tr('release.page'))+'</a>'
    const title=tr('release.title')
    const versions='Frame Commander '+esc(appVersion)+(info.newer?' → '+esc(info.version):'')
    if(!info.asset){
      const reason=!info.version?'none':info.newer?'unavailable':'current'
      await dialog(title,versions+'\n\n'+esc(tr('release.'+reason))+'\n\n'+link)
      return
    }
    const asset=info.asset
    const description=versions+'\n'+esc(asset.file)+' · '+(asset.size/1048576).toFixed(1)+' MiB\n\n'+
      esc(tr(info.installer?'release.setup':'release.portable'))+'\n\n'+link
    if(!await dialog(title,description,tr('release.install')))return
    let finished=false
    const closing=dialog(title,esc(asset.file)+'\n\n'+esc(tr('release.wait')))
    closing.then(()=>{if(!finished)call('cancelRelease').catch(()=>{})})
    try{
      await call('installRelease',{version:info.version,digest:asset.digest})
    }catch(error){
      if(!error.canceled)notify(error.message===tr('release.busy')?error.message:tr('release.error'),true)
    }finally{
      finished=true
      if($('dialog').open)$('dialog').close('no')
    }
  }catch{if(!background)notify(tr('release.failed'),true)}
  finally{releasePending=false}
}
