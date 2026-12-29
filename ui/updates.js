// Releases normally have separate Russian and English sections. A single
// description from an older release or fork is still useful in either locale.
function releaseChanges(info) {
  if(!info.version || (!info.newer && info.version!==appVersion))return ''
  const body=(info.notes||'').replace(/\r\n?/g,'\n').trim()
  const parts=body.split(/^#{1,6}[ \t]+(Что нового|What['’]s (?:new|changed))[ \t:]*$/im)
  const sections={}
  for(let i=1;i<parts.length;i+=2){
    const language=/^what/i.test(parts[i])?'en':'ru'
    sections[language]=parts[i+1].trim()
  }
  const text=sections[uiLocale.slice(0,2)]||sections.en||sections.ru||parts[0]
  // Never insert remote HTML, image URLs or link targets. Only the release
  // page constructed by Commander is actionable in the dialog.
  const lines=[]
  for(const entry of text.split('\n')){
    const line=entry.trim().replace(/^#{1,6}\s+/,'').replace(/!\[([^\[\]]*)\]\([^)]*\)/g,'')
      .replace(/\[([^\[\]]+)\]\([^)]*\)/g,'$1').replace(/\*\*|\x60/g,'').trim()
    if(!line || /^(?:full changelog|полный список изменений)(?:$|:)|^[-*_]{3,}$/i.test(line))continue
    if(lines.length===256){lines.push('<div>…</div>');break}
    const item=/^[-*+]\s+/.test(line)
    lines.push('<div'+(item?' class="releaseItem"':'')+'>'+esc(line.replace(/^[-*+]\s+/,''))+'</div>')
  }
  if(!lines.length&&!info.newer)return ''
  const heading=esc(tr('release.changes').replace('{0}',info.version))
  return '<section class="releaseChanges"><h2 id="changesHeading">'+heading+'</h2>'+
    '<div class="releaseNotes" role="region" aria-labelledby="changesHeading" tabindex="0">'+
    (lines.join('')||esc(tr('release.noNotes')))+'</div></section>'
}

let releasePending=false, releaseQuery=null
async function checkCommanderUpdates(background=false) {
  const box=$('dialog')
  if(releasePending)return
  if(box.open){
    // A pairing prompt can still be open when the startup timer fires.
    if(background)box.addEventListener('close',()=>checkCommanderUpdates(true),{once:true})
    return
  }
  if(!background)releasePending=true
  try {
    if(!background)notify(tr('release.checking'))
    // An explicit check during the startup request should still open the result dialog.
    const info=await (releaseQuery??=call('checkRelease'))
    if(background){
      if(!releasePending&&info.newer)notify(tr('release.new')+' · '+info.version,false,null,
        {label:tr('release.title'),run:()=>checkCommanderUpdates()})
      return
    }
    $('toast').hidden=true
    if(box.open)return
    const link='<a href="'+esc(info.page)+'" target="_blank" rel="noopener noreferrer">'+esc(tr('release.page'))+'</a>'
    const title=tr('release.title')
    const versions='Frame Commander '+esc(appVersion)+(info.newer?' → '+esc(info.version):'')
    const changes=releaseChanges(info)
    if(!info.asset){
      const reason=!info.version?'none':info.newer?'unavailable':'current'
      await dialog(title,versions+'\n\n'+esc(tr('release.'+reason))+(changes||'\n\n')+link)
      return
    }
    const asset=info.asset
    const description=versions+'\n'+esc(asset.file)+' · '+(asset.size/1048576).toFixed(1)+' MiB'+(changes||'\n\n')+
      esc(tr(info.installer?'release.setup':'release.portable'))+'\n\n'+link
    if(!await dialog(title,description,tr('release.install')))return
    let finished=false,canceled=false
    const closing=dialog(title,esc(asset.file)+'\n\n'+esc(tr('release.wait')))
    const waitHandler=box.onclose
    closing.then(()=>{
      if(finished)return
      canceled=true
      call('cancelRelease').catch(()=>{})
    })
    try{
      await call('installRelease',{version:info.version,digest:asset.digest})
    }catch(error){
      if(!canceled)notify(error.message===tr('release.busy')?error.message:tr('release.error'),true)
    }finally{
      finished=true
      if(box.open && box.onclose===waitHandler)box.close('no')
    }
  }catch{if(!background)notify(tr('release.failed'),true)}
  finally{
    releaseQuery=null
    if(!background)releasePending=false
  }
}
