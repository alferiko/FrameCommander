'use strict'

// Report just the event category. Browser errors may include source text and data.
let faultAt = -Infinity
function reportInterfaceFault(){
  if(!bridge || performance.now()-faultAt<5000)return
  faultAt=performance.now()
  call('interfaceError').catch(()=>{})
}
window.addEventListener('error',reportInterfaceFault)
window.addEventListener('unhandledrejection',reportInterfaceFault)

let preparingDiagnostics=false
async function showDiagnostics(){
  if(preparingDiagnostics || $('dialog').open)return
  preparingDiagnostics=true
  try{
    const view=await call('diagnosticPreview')
    if($('dialog').open)return
    const text=key=>esc(tr('diagnostics.'+key))
    const closed=dialog(tr('diagnostics.title'),`
      <section id="diagnosticView">
        <p>${text('privacy')}</p>
        <div class="reportFile">${icon('file')} <strong>${esc(view.file)}</strong></div>
        <details open><summary>${text('preview')} · diagnostics.txt</summary>
          <pre tabindex="0" dir="ltr">${esc(view.text)}</pre>
        </details>
        <div class="reportNote">${text('public')} <strong>${esc(view.repository)}</strong></div>
        <div id="reportStatus" role="status" aria-live="polite">${text('local')}</div>
        <div class="reportActions">
          <button type="button" class="gray" id="saveReport">${icon('download')}${text('save')}</button>
          <button type="button" class="blue" id="issueReport">${text('github')}${icon('external')}</button>
        </div>
      </section>`)
    const root=$('diagnosticView'),status=$('reportStatus'),save=$('saveReport'),issue=$('issueReport')
    let saved=false
    async function perform(openIssue){
      if(save.disabled)return
      save.disabled=issue.disabled=true
      status.classList.remove('failed')
      const args={id:view.id}
      try{
        if(!saved){
          await call('diagnosticSave',args)
          saved=true
          save.innerHTML=icon('folder')+text('folder')
          status.textContent=tr('diagnostics.saved')
          if(!openIssue)return
        }
        if(!root.isConnected || !$('dialog').open)return
        await call(openIssue?'diagnosticIssue':'diagnosticFolder',args)
        if(openIssue)status.textContent=tr('diagnostics.attach')
      }catch{
        status.classList.add('failed')
        status.textContent=tr(saved?'diagnostics.openFailed':'diagnostics.saveFailed')
      }finally{save.disabled=issue.disabled=false}
    }
    save.onclick=()=>perform(false)
    issue.onclick=()=>perform(true)
    await closed
  }finally{preparingDiagnostics=false}
}
