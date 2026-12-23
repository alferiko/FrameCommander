'use strict'
const ratings={'0':tr('catalog.unrated'),'1':tr('steam.unsupported'),'2':tr('steam.playable'),'3':tr('steam.verified')}
let frameFilters={}
async function steamGames(ctx){
  const section=toolPage
  const shop=toolPage==='steamStore'
  const snapshot=online?toolRequest('steamCache').catch(()=>null):Promise.resolve(null)
  const account=online&&!shop?toolRequest('owned').catch(()=>null):Promise.resolve(null)
  const known=new Map(),installed=new Set(),details=new Map()
  const key=g=>String(g.id)
  const rating=g=>String(g.rating&&g.rating!=='0'?g.rating:known.get(key(g))?.rating||0)
  const price=g=>g.cents===0?tr('steam.free'):g.cents==null?tr('steam.priceUnavailable'):
    new Intl.NumberFormat(uiLocale,{style:'currency',currency:g.currency}).format(g.cents/100)
  let results=[],verified=false,limit=40,requestId=0,cached=false,queue=new Map(),loading=false,error='',scanError=false
  ctx.html(`<div class="toolLine storeBar"><input class="fill" id="steamTerm" type="search" maxlength="160" placeholder="${shop?tr('steam.searchSteamStore'):tr('steam.searchLibrary')}">
    ${shop?`<button id="doSearch" class="blue">${tr('steam.search')}</button>`:`<button class="gray" id="readOwned">${tr('index.refresh')}</button>`}
    ${shop?`<select id="steamPrice"><option value="">${tr('steam.anyPrice')}</option><option value="free">${tr('steam.free')}</option><option value="paid">${tr('steam.paid')}</option></select>`:`<label><input id="notInstalled" type="checkbox"> ${tr('steam.notInstalled')}</label>`}
    </div><div class="frameChoices" role="group" aria-label="${tr('steam.steamFrameCompatibility')}"><b>Steam Frame</b><div id="frameRatings"></div></div><p id="libraryInfo"></p><div id="steamFound"></div><button class="gray" id="moreSteam" hidden>${tr('catalog.showMore')}</button>`)
  function info(id){
    if(!details.has(id))details.set(id,call('gameDetails',{id}).catch(()=>null))
    return details.get(id)
  }
  ctx.listen($('toolStage'),'scroll',hideDescription)
  ctx.onExit(hideDescription)
  function bind(button){
    const id=button.dataset.listing
    const game={source:'Steam',name:button.querySelector('span').textContent}
    const load=async()=>{
      game.card=await info(id)
      if(ctx.live())paintCover(button,game)
    }
    const show=()=>{
      hideDescription()
      hovered=button
      popupTimer=setTimeout(()=>{describe(button,game);load()},220)
    }
    button.onmouseenter=button.onfocus=show
    button.onmouseleave=button.onblur=()=>{if(hovered===button)hideDescription()}
    const img=button.querySelector('img')
    img.onerror=()=>{img.remove();if(ctx.live()&&button.isConnected)load()}
    img.src=button.dataset.image||'https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/'+id+'/header.jpg'
  }
  function updateProgress(){
    for(const slot of all('#steamFound [data-download]')){
      const row=queue.get(slot.dataset.download)
      slot.hidden=!row
      if(row)slot.innerHTML=`<small>${tr('steam.downloading')} ${size(row.done)} ${tr('app.of')} ${size(row.total)}</small><progress max="${row.total}" value="${row.done}"></progress>`
    }
  }
  function render(){
    if(!ctx.live())return
    hideDescription()
    const filter=frameFilters[section]||'', term=$('steamTerm').value.trim().toLowerCase(),priceFilter=$('steamPrice')?.value
    const list=results.filter(g=>/^[1-9]\d{0,9}$/.test(key(g))&&(!filter||rating(g)===filter)&&(!priceFilter||g.cents!=null&&(priceFilter==='free'?g.cents===0:g.cents>0))&&
      (shop||((!$('notInstalled').checked||!installed.has(key(g)))&&(g.name.toLowerCase().includes(term)||key(g).includes(term)))))
    const choices=[['',tr('steam.allGames')],['3',tr('steam.verified')],['2',tr('steam.playable')],['1',tr('steam.unsupported')],['0',tr('catalog.unrated')]]
    $('frameRatings').innerHTML=choices.map(([id,text])=>'<button data-compat="'+id+'" aria-pressed="'+(filter===id)+'">'+text+'</button>').join('')
    $('libraryInfo').textContent=loading?tr('steam.loadingGames'):error||(shop?
      (cached?`${tr('steam.savedSelectionPricesMayChange')} `:storeQuery?`${tr('steam.searchResults')} `:`${tr('steam.topSellersDealsAndNewReleases')} `)+
      `${tr('steam.usStore')} `+list.length+(online?'':` ${tr('steam.connectHeadsetToInstall')}`):
      (verified?tr('steam.steamAccountLibrary'):tr('steam.steamHasNotRespondedYetShowing'))+' · '+list.length)
    if(scanError)$('libraryInfo').textContent+=` ${tr('steam.couldNotCheckInstalledGamesOn')}`
    $('steamFound').innerHTML=loading?'':list.slice(0,limit).map(g=>{
      const id=key(g),title=esc(g.name)
      const meta=esc(ratings[rating(g)]||ratings[0])
      return `<article class="library"><button class="cover" data-listing="${id}" data-image="${esc(g.image||'')}" data-steam-info="${id}" aria-label="${tr('app.gameDescription')} ${title}">
        ${icon('game')}<span>${title}</span><img loading="lazy" alt="" draggable="false" referrerpolicy="no-referrer"></button>
        <div class="gameInfo"><b title="${title}">${title}</b><div class="gameMeta"><span title="Steam Frame · ${meta}">${meta}</span>
        <small>${shop?esc(price(g)):'AppID '+id}</small></div>
        <div data-download="${id}" hidden></div><div class="gameActions">
        ${installed.has(id)?'<button class="gray" data-installed="'+id+`">${tr('catalog.installed')}</button>`:
        `<button class="blue" data-steam-install="${id}" ${!online||busy?'disabled':''}>${tr('index.install')}</button>`}
        <button class="gray" data-steam-info="${id}">${tr('steam.details')}</button></div></div></article>`
    }).join('')||(error?`<button id="retryStore" class="gray">${tr('steam.retry')}</button>`:empty(tr('steam.noMatchingGamesChangeYourSearch'),false,'game'))
    if($('retryStore'))$('retryStore').onclick=()=>renderTool(toolPage)
    all('#steamFound [data-listing]').forEach(bind)
    $('moreSteam').hidden=loading||list.length<=limit
    updateProgress()
  }
  $('steamFound').onclick=async e=>{
    const button=e.target.closest('button')
    if(!button)return
    const id=button.dataset.steamInfo||button.dataset.steamInstall||button.dataset.installed
    const row=results.find(g=>key(g)===id)
    if(!row)return
    try{
      if(button.dataset.steamInfo){
        button.disabled=true
        const data=await info(id)
        if(ctx.live())await dialog(row.name,esc(data?.description||tr('steam.descriptionUnavailable'))+'\n\nSteam Frame · '+esc(ratings[rating(row)]||ratings[0])+(shop?' · '+esc(price(row)):''))
      }else if(button.dataset.installed){
        gameFilters.delete('installed');go('games');$('gameSource').value='';$('gameFilter').value=id;drawLibrary()
      }else if(online&&!busy){
        $('steamId').value=id
        await steamInstall()
      }
    }catch(e){report(e)}finally{button.disabled=false}
  }
  $('moreSteam').onclick=()=>{limit+=40;render()}
  $('frameRatings').onclick=e=>{
    const button=e.target.closest('[data-compat]')
    if(!button)return
    frameFilters[section]=button.dataset.compat;limit=40;render()
    $('frameRatings').querySelector('[aria-pressed=true]').focus({preventScroll:true})
  }
  async function search(){
    const current=++requestId
    storeQuery=$('steamTerm').value.trim()
    loading=true;error='';limit=40;render()
    try{
      const data=await call('steamBrowse',{query:storeQuery})
      if(current!==requestId||!ctx.live())return
      results=data.items;cached=data.cached
    }catch(e){if(current===requestId){error=e.message;results=[]}}
    finally{if(current===requestId){loading=false;render()}}
  }
  if(shop){
    $('steamTerm').value=storeQuery
    $('steamPrice').onchange=render
    $('doSearch').onclick=search
    $('steamTerm').onkeydown=e=>{if(e.key==='Enter')search()}
    $('steamTerm').oninput=()=>{if(!$('steamTerm').value&&storeQuery)search()}
  }else{
    $('steamTerm').oninput=$('notInstalled').onchange=render
    $('readOwned').onclick=()=>renderTool(toolPage)
    loading=true;render()
  }
  const storeLoad=shop?search():Promise.resolve()
  const [data,owned]=await Promise.all([snapshot,account])
  if(!ctx.live())return
  scanError=online&&!data
  if(data){
    for(const game of data.cache)known.set(key(game),game)
    for(const game of data.items)if(game.installed)installed.add(key(game))
  }
  if(!shop){
    verified=Array.isArray(owned)
    const source=verified?owned:[...data?.items||[],...data?.cache||[]]
    results=[...new Map(source.map(g=>[key(g),g])).values()]
      .filter(g=>/^[1-9]\d{0,9}$/.test(key(g))).sort((a,b)=>a.name.localeCompare(b.name,uiLocale,{numeric:true}))
    loading=false
  }
  await storeLoad
  if(!ctx.live())return
  render()
  if(!online)return
  let timer
  async function downloads(){
    try{
      const items=await toolRequest('downloads')
      if(!ctx.live())return
      queue=new Map(items.filter(g=>g.total>g.done&&g.done>0).map(g=>[key(g),g]))
      updateProgress()
    }catch{}
    finally{if(ctx.live())timer=setTimeout(downloads,5000)}
  }
  downloads()
  ctx.onExit(()=>clearTimeout(timer))
}
