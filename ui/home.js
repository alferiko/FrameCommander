'use strict'

// Keep the installed inventory separate from the filtered/running Games tab.
// Catalog slots belong to a single SSH connection and are checked again by the host.
const homeLauncher=(()=>{
  const lastButton=$('playLast'), choose=$('chooseGame')
  let items=[],last=null,loaded=0,pending=null,failure='',generation=0

  function update(){
    const locked=!online||busy||connecting||powerPending||!!launching||!!quitting
    const name=launching?.name||last?.name
    $('lastCaption').textContent=tr(launching?'app.launching':last?'home.playAgain':'home.lastGame')
    $('lastTitle').textContent=name||tr(pending?'app.loading':failure?'home.loadFailed':'home.noLastGame')
    lastButton.title=name||failure||tr('home.noLastGame')
    lastButton.disabled=locked||!last||!!pending
    choose.disabled=locked
    for(const button of all('#homeActions [data-power]'))button.disabled=locked||running
  }

  function recent(){
    const saved=layout.lastGame
    const timestamp=g=>Math.max(g.lastPlayed||0,saved?.id===g.launchId?saved.at:0)
    last=null
    for(const g of items){
      if(timestamp(g)>(last?timestamp(last):0))last=g
    }
    update()
  }

  function reset(){
    ++generation
    items=[]
    last=pending=null
    loaded=0
    failure=''
    if($('dialog').open&&$('gameChoices'))$('dialog').close('no')
    update()
  }

  function load(force=false){
    if(pending)return pending
    if(!online||active!=='home'||(!force&&Date.now()-loaded<15000))return
    const seq=generation
    failure=''
    pending=call('library',{quick:true}).then(({games})=>{
      if(seq!==generation||!online)return
      const byId=new Map()
      games.forEach((g,slot)=>{
        if(!g.launchId||displayLabel(g.source)===tr('app.steamRuntimes')||['250820','1009850'].includes(g.launchId))return
        if(layout.software[appIdentity(g)]??g.software)return
        const old=byId.get(g.launchId)
        if(!old||g.metaId)byId.set(g.launchId,{...g,slot})
      })
      items=[...byId.values()].sort((a,b)=>a.name.localeCompare(b.name,uiLocale,{numeric:true}))
      loaded=Date.now()
    }).catch(e=>{
      if(seq!==generation)return
      items=[]
      loaded=0
      failure=e.message||tr('home.loadFailed')
    }).finally(()=>{
      if(seq!==generation)return
      pending=null
      recent()
    })
    update()
    return pending
  }

  async function picker(){
    if(choose.disabled||$('dialog').open)return
    const seq=generation
    const closed=dialog(tr('home.chooseGame'),
      '<div class="gamePickerBar"><input id="gameSearch" type="search" autocomplete="off" placeholder="'+esc(tr('home.findGame'))+
      '" aria-label="'+esc(tr('home.findGame'))+'"><button class="sq" id="reloadChoices" title="'+esc(tr('index.refresh'))+
      '" aria-label="'+esc(tr('index.refresh'))+'">'+icon('refresh')+'</button></div><div id="gameChoices"></div>')
    const search=$('gameSearch'), list=$('gameChoices'), reload=$('reloadChoices')
    let selected=null
    function render(){
      if(!list.isConnected||seq!==generation)return
      const text=search.value.toLowerCase().trim()
      const rows=last?[last,...items.filter(g=>g!==last)]:items
      const shown=rows.filter(g=>[g.name,g.appId||g.launchId,displayLabel(g.source)].join(' ').toLowerCase().includes(text))
      list.replaceChildren()
      reload.disabled=!!pending
      if(pending||!shown.length){
        const note=document.createElement('p')
        note.textContent=pending?tr('app.readingSteamAndNonSteamLibraries'):
          failure||tr(items.length?'app.noGamesFoundCheckYourFilter':'home.none')
        list.append(note)
        return
      }
      for(const game of shown){
        const row=document.createElement('button')
        row.innerHTML=icon('play')+'<span>'+esc(game.name)+'</span><small>'+
          esc([game===last?tr('home.lastGame'):'',displayLabel(game.source)].filter(Boolean).join(' · '))+'</small>'
        row.onclick=()=>{selected=game;$('dialog').close('play')}
        list.append(row)
      }
    }
    async function refresh(force){
      const task=load(force)
      render()
      if(task){await task;render()}
    }
    search.oninput=render
    search.onkeydown=e=>{
      if(e.key==='Enter'&&!e.isComposing){e.preventDefault();list.querySelector('button')?.click()}
    }
    reload.onclick=()=>refresh(true)
    refresh(false)
    search.focus()
    await closed
    if(selected&&seq===generation&&active==='home'&&items.includes(selected))await playGame(selected,true)
  }

  async function replay(){
    if(lastButton.disabled||!last)return
    const id=last.launchId, seq=generation
    await load()
    if(seq!==generation||active!=='home'||!online||$('dialog').open)return
    if(failure||id!==last?.launchId)return notify(failure||tr('home.launchChanged'),true)
    await playGame(last,true)
  }
  lastButton.onclick=()=>replay().catch(report)
  choose.onclick=()=>picker().catch(report)
  document.addEventListener('visibilitychange',()=>{
    if(!document.hidden&&active==='home'&&online&&!busy&&!$('dialog').open)load()
  })
  return {update,reset,enter:()=>load(true),played(game){
    layout.lastGame=game
    recent()
  }}
})()
