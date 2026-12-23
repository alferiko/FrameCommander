'use strict'

// Keep terminal traffic out of the one-shot command form, its history and the log.
const sshTerminal=(()=>{
  const screen=$('ptyScreen'), sessions=[]
  let assets, current=null, interactive=true, serial=0

  function loadAssets(){
    // Load the bundled emulator only when the console is first opened.
    if(!assets)assets=Promise.all(['xterm.css','xterm.js','addon-fit.js'].map(name=>
      new Promise((resolve,reject)=>{
        const css=name.endsWith('.css'), node=document.createElement(css?'link':'script')
        node.onload=resolve
        node.onerror=reject
        if(css){node.rel='stylesheet';node.href=name}
        else node.src=name
        document.head.append(node)
      }))).catch(()=>{assets=null;throw new Error(tr('terminal.openFailed'))})
    return assets
  }

  function hint(){
    return tr(!interactive?'index.eachCommandRunsInASeparate':!current||current.ended?'terminal.reopenHint':'terminal.hint')
  }

  function status(){
    const live=!!current?.ready, ended=!current||current.ended
    const message=current?.message||tr('terminal.noTabs')
    $('ptyStatus').textContent=message
    $('ptyStatus').title=message
    $('ptyStatus').dataset.live=String(live)
    $('ptyEnd').disabled=$('ptyInterrupt').disabled=!live
    $('ptyEnd').hidden=$('ptyInterrupt').hidden=ended
    $('ptyNew').hidden=!ended
    const full=sessions.length>=terminalLimit
    $('ptyAdd').disabled=full
    $('ptyBar').title=full?tr('terminal.limit'):''
    $('consoleHint').textContent=hint()
  }

  function update(s,message){
    s.message=message
    s.tab.dataset.state=s.ended?'ended':s.ready?'live':'opening'
    s.label.title=s.name+' · '+message
    if(current===s)status()
  }

  function focus(){
    if(active!=='terminal'||!online||$('dialog').open||$('copyProgress').open)return
    if(!interactive)$('command').focus()
    else if(!current||current.ended)$('ptyNew').focus()
    else current?.term?.focus()
  }

  function activate(s){
    current=s
    for(const item of sessions){
      item.view.hidden=item!==s
      item.tab.classList.toggle('active',item===s)
      item.label.setAttribute('aria-pressed',String(item===s))
    }
    status()
    if(s){
      s.tab.scrollIntoView({block:'nearest',inline:'nearest'})
      fit(s)
    }
    focus()
  }

  function finish(s,message=tr('terminal.ended')){
    if(s.ended)return
    s.ended=true
    s.ready=false
    s.observer?.disconnect()
    if(s.term)s.term.options.disableStdin=true
    update(s,message)
    if(s.requested)call('ptyClose',{id:s.id}).catch(()=>{})
  }

  function dispose(s){
    finish(s)
    s.term?.dispose()
    s.view.remove()
    s.tab.remove()
    sessions.splice(sessions.indexOf(s),1)
    if(s===current)current=null
  }

  async function closeTab(s){
    if(!await confirmClose(s)){focus();return}
    const index=sessions.indexOf(s)
    if(index<0)return
    dispose(s)
    activate(current||sessions[index]||sessions.at(-1)||null)
  }

  // Serialize writes, including pasted text and terminal replies. No local
  // echo: only the remote PTY decides which bytes are displayed.
  function input(s,value,binary=false){
    if(!s.ready)return
    const bytes=binary?Uint8Array.from(value,c=>c.charCodeAt(0)):new TextEncoder().encode(value)
    s.writes=s.writes.then(async()=>{
      try{
        for(let i=0;i<bytes.length && s.ready;i+=16384){
          const block=bytes.subarray(i,i+16384)
          const data=block.toBase64?block.toBase64():btoa(String.fromCharCode(...block))
          await call('ptyWrite',{id:s.id,data})
        }
      }finally{bytes.fill(0)}
    }).catch(()=>finish(s,tr('terminal.failed')))
  }

  function fit(s){
    if(s!==current||s.ended||!s.fit||!screen.clientWidth||!screen.clientHeight)return
    s.fit.fit()
    const {cols,rows}=s.term
    if(!s.ready||s.cols===cols&&s.rows===rows)return
    s.cols=cols
    s.rows=rows
    call('ptyResize',{id:s.id,cols,rows}).catch(()=>finish(s,tr('terminal.failed')))
  }

  async function start(replace=null){
    if(!online||!interactive||(!replace&&sessions.length>=terminalLimit))return
    const index=replace?sessions.indexOf(replace):sessions.length
    if(replace)dispose(replace)
    const number=replace?.number||++serial
    const s={
      id:crypto.randomUUID(),ready:false,ended:false,writes:Promise.resolve(),
      number,name:tr('terminal.mode')+' '+number,
      tab:document.createElement('div'),label:document.createElement('button'),view:document.createElement('div')
    }
    s.view.className='ptyViewport'
    s.view.id='viewport-'+s.id
    s.tab.className='ptyTab'
    s.label.className='ptyLabel'
    s.label.innerHTML='<span><span class="ptyWord">'+esc(tr('terminal.mode'))+' </span>'+number+'</span>'
    s.label.setAttribute('aria-label',s.name)
    s.label.setAttribute('aria-controls',s.view.id)
    s.label.onclick=()=>activate(s)
    const close=document.createElement('button')
    close.className='ptyClose'
    close.innerHTML=icon('close')
    close.title=tr('terminal.closeTab')+' · '+s.name
    close.setAttribute('aria-label',close.title)
    close.onclick=()=>closeTab(s)
    s.tab.append(s.label,close)
    $('ptyTabs').insertBefore(s.tab,sessions[index]?.tab||null)
    screen.insertBefore(s.view,sessions[index]?.view||null)
    sessions.splice(index,0,s)
    update(s,tr('terminal.opening'))
    activate(s)
    try{
      await loadAssets()
      if(s.ended)return
      const term=s.term=new Terminal({
        fontFamily:'Consolas, "Cascadia Mono", monospace',fontSize:15,lineHeight:1.15,
        theme:{background:'#10171e',foreground:'#d4dfe8',cursor:'#66c0f4',selectionBackground:'#365775'},
        cursorBlink:true,scrollback:3000,disableStdin:true,logLevel:'off',
        linkHandler:{activate(){}}
      })
      s.fit=new FitAddon.FitAddon()
      term.loadAddon(s.fit)
      term.open(s.view)
      term.textarea.setAttribute('aria-label',s.name)
      term.textarea.setAttribute('autocomplete','off')
      term.textarea.spellcheck=false
      // Terminal output may contain untrusted escape sequences. Neither
      // clipboard access nor links are provided to the remote program.
      term.parser.registerOscHandler(52,()=>true)
      term.parser.registerOscHandler(8,()=>true)
      term.attachCustomKeyEventHandler(e=>{
        if(e.ctrlKey&&e.shiftKey&&e.code==='KeyC'){
          if(e.type==='keydown'&&term.hasSelection())document.execCommand('copy')
          return false
        }
        return true
      })
      term.onData(data=>input(s,data))
      term.onBinary(data=>input(s,data,true))
      s.observer=new ResizeObserver(()=>fit(s))
      s.observer.observe(s.view)
      fit(s)
      s.cols=term.cols
      s.rows=term.rows
      s.requested=true
      await call('ptyOpen',{id:s.id,cols:s.cols,rows:s.rows})
      if(s.ended)return
      s.ready=true
      term.options.disableStdin=false
      update(s,tr('terminal.live'))
      fit(s)
      if(s===current&&interactive)focus()
      while(s.ready){
        const data=await call('ptyRead',{id:s.id})
        if(s.ended)return
        if(!data){finish(s);return}
        // Let xterm decode UTF-8 across chunks and finish parsing each block
        // before asking the native host for more.
        await new Promise(resolve=>term.write(decodeFragment(data),resolve))
      }
    }catch(error){
      finish(s,error.message===tr('terminal.overflow')?error.message:tr(s.ready?'terminal.failed':'terminal.openFailed'))
    }
  }

  function select(useTerminal){
    interactive=useTerminal
    $('interactiveMode').setAttribute('aria-pressed',String(interactive))
    $('singleMode').setAttribute('aria-pressed',String(!interactive))
    $('ptyActions').hidden=$('ptyPanel').hidden=!interactive
    $('commandStatus').hidden=$('singlePanel').hidden=interactive
    $('consoleHint').textContent=hint()
  }
  function show(useTerminal=interactive){
    select(useTerminal)
    if(interactive&&!current){start();return}
    if(interactive)fit(current)
    focus()
  }
  async function confirmClose(s=null){
    if(s?s.ended:!sessions.some(item=>!item.ended))return true
    const many=!s&&sessions.length>1
    const label=s&&sessions.length>1?'<b>'+esc(s.name)+'</b><br>':''
    return dialog(tr(many?'terminal.confirmAllTitle':'terminal.confirmTitle'),
      label+esc(tr(many?'terminal.confirmAll':'terminal.confirm')),tr(many?'terminal.endAll':'terminal.end'),false,true)
  }

  // Only an explicit local gesture can access the Windows clipboard. Keep
  // the target fixed across the async read and any confirmation dialog.
  let clipboardBusy=false
  async function copyOrPaste(){
    const s=interactive?current:null, field=$('command'), commandAtClick=commandId
    const valid=()=>online&&active==='terminal'&&!$('dialog').open&&!$('copyProgress').open&&
      (s?interactive&&current===s:!interactive&&commandId===commandAtClick)
    if(!valid()||clipboardBusy)return
    clipboardBusy=true
    try{
      const selection=window.getSelection()
      const outputSelected=!s&&!selection.isCollapsed&&$('output').contains(selection.anchorNode)
      const selected=s?s.term?.hasSelection():outputSelected||field.selectionStart!==field.selectionEnd
      if(selected){
        const text=s?s.term.getSelection():outputSelected?selection.toString():field.value.slice(field.selectionStart,field.selectionEnd)
        if(text)await call('consoleCopy',{text})
        if(!valid())return
        if(s)s.term.clearSelection()
        else if(outputSelected)selection.removeAllRanges()
        else field.setSelectionRange(field.selectionEnd,field.selectionEnd)
        return
      }
      if(s?!s.ready:field.disabled)return
      const text=await call('consolePaste')
      if(!text||!valid())return
      if(s){
        if(!s.ready)return
        if(/[\x00-\x1f\x7f]/.test(text)&&!await dialog(tr('terminal.confirmPaste'),
          esc(tr('terminal.pasteWarning')),tr('terminal.paste'),false,true))return
        if(valid()&&s.ready)s.term.paste(text)
      }else if(!field.disabled){
        const line=text.replace(/\r\n?|\n/g,' ')
        if(field.value.length+line.length>field.maxLength){notify(tr('terminal.tooLong'),true);return}
        field.setRangeText(line,field.selectionStart,field.selectionEnd,'end')
        commandControls()
      }
    }catch{notify(tr('terminal.clipboardFailed'),true)}
    finally{
      clipboardBusy=false
      if(valid())focus()
    }
  }

  for(const type of ['mousedown','mouseup','contextmenu']){
    $('shell').addEventListener(type,e=>{
      if(e.button!==2||!e.target.closest('#ptyScreen,#output,#command'))return
      // Do not also forward a mouse report to an editor or clear its selection.
      e.preventDefault()
      e.stopPropagation()
      if(type==='contextmenu'&&e.isTrusted)copyOrPaste()
    },true)
  }

  $('interactiveMode').onclick=()=>show(true)
  $('singleMode').onclick=()=>show(false)
  $('ptyInterrupt').onclick=()=>{
    if(current?.ready)input(current,'\x03')
    focus()
  }
  $('ptyEnd').onclick=async()=>{
    const s=current
    if(s && await confirmClose(s))finish(s)
    focus()
  }
  $('ptyNew').onclick=()=>start(current)
  $('ptyAdd').onclick=()=>start()
  $('clearConsole').onclick=()=>{
    if(interactive)current?.term?.clear()
    else{clearTerminal();commandControls()}
    focus()
  }
  return {show,confirmClose,reset(){
    for(const s of [...sessions])dispose(s)
    serial=0
    select(true)
    status()
  }}
})()
