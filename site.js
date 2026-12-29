'use strict'
const $ = s => document.querySelector(s)
const all = s => [...document.querySelectorAll(s)]
const repo = 'https://github.com/alferiko/FrameCommander'
const lang = document.documentElement.lang
const assetRoot = new URL('assets/', document.currentScript.src)
const languageLinks = all('[data-lang]')

// Both languages have complete HTML and direct links even with JavaScript off.
function syncLinks(){
  for(const a of languageLinks)a.hash=location.hash
}
syncLinks()
window.addEventListener('hashchange',syncLinks)
let choice
try {
  choice=localStorage.getItem('frame.language') || navigator.language.split('-')[0]
} catch {}
if(lang==='en' && choice==='ru' && !location.search)
  location.replace($('[data-lang="ru"]').href)
for(const link of languageLinks)link.addEventListener('click',()=>{
  try { localStorage.setItem('frame.language',link.dataset.lang) }
  catch { if(link.dataset.lang==='en')link.search='lang=en' }
})
const linux = /Linux/i.test(navigator.platform) && !/Android/i.test(navigator.userAgent)
const primary = $('#primary')
if(linux){
  primary.dataset.file='linux'
  primary.href=$('.builds [data-file="linux"]').href
  primary.querySelector('span').textContent=lang==='ru'?'Скачать для Linux':'Download for Linux'
  primary.querySelector('use').setAttribute('href','#downloadIcon')
}
const features=all('[data-screen]')
const viewer=$('#viewer'), image=$('#preview')
let index=0
function select(i){
  index=(i+features.length)%features.length
  features.forEach((b,j)=>b.setAttribute('aria-pressed',j===index))
  all('#dots i').forEach((el,j)=>el.classList.toggle('selected',j===index))
  const item=features[index]
  image.src=new URL(item.dataset.screen+'-'+lang+'.png',assetRoot).href
  image.alt=item.querySelector('b').textContent
  if(viewer.open){
    $('#large').src=image.src
    $('#large').alt=image.alt
  }
}
select(0)
features.forEach((button,i)=>button.onclick=()=>select(i))
for(const btn of all('[data-step]'))btn.onclick=()=>select(index+Number(btn.dataset.step))
$('#zoom').onclick=()=>{viewer.dataset.single='';viewer.showModal();select(index)}
for(const button of all('#moduleZoom, #companionZoom'))button.onclick=()=>{
  const shot=button.querySelector('img')
  viewer.dataset.single='yes'
  $('#large').src=shot.src
  $('#large').alt=shot.alt
  viewer.showModal()
}
$('#closeViewer').onclick=()=>viewer.close()
viewer.onclick=e=>{if(e.target===viewer)viewer.close()}
document.addEventListener('keydown',e=>{
  if(viewer.open && viewer.dataset.single)return
  if((viewer.open||e.target.closest('.showcase')) && ['ArrowLeft','ArrowRight'].includes(e.key)){
    e.preventDefault()
    select(index+(e.key==='ArrowRight'?1:-1))
    if(features.includes(e.target))features[index].focus()
  }
})
// Keep the verified release links usable if the public GitHub API is offline or rate limited.
async function updateDownloads(){
  const controller=new AbortController()
  const timer=setTimeout(()=>controller.abort(),6000)
  try{
    const reply=await fetch('https://api.github.com/repos/alferiko/FrameCommander/releases/latest',
      {credentials:'omit',signal:controller.signal,referrerPolicy:'no-referrer'})
    if(!reply.ok)return
    const release=await reply.json()
    const tag=release.tag_name
    if(release.draft||release.prerelease||!/^v\d{1,5}\.\d{1,5}\.\d{1,5}$/.test(tag))return
    const current=$('[data-version]').textContent.slice(1).split('.').map(Number)
    const changes=tag.slice(1).split('.').map((n,i)=>Number(n)-current[i])
    if(changes.find(n=>n!==0)<0)return
    const prefix='FrameCommander-'+tag.slice(1)+'-'
    const names={setup:prefix+'Setup-x64.exe',compact:prefix+'win-x64.zip',portable:prefix+'Portable-win-x64.zip',
      linux:prefix+'linux-x64-preview.tar.gz',sums:'SHA256SUMS.txt'}
    const assets=new Map(release.assets.filter(a=>a.state==='uploaded'&&a.size>0).map(a=>[a.name,a.size]))
    if(!Object.values(names).every(n=>assets.has(n)))return
    for(const node of all('[data-file]')){
      const name=names[node.dataset.file]
      node.href=repo+'/releases/download/'+tag+'/'+name
      const code=node.querySelector('code')
      if(code)code.textContent=code.textContent+' · '+Math.ceil(assets.get(name)/1048576)+' MiB'
    }
    for(const node of all('[data-version]'))node.textContent=tag
    for(const node of all('[data-page="release"]'))node.href=repo+'/releases/tag/'+tag
  }catch{}finally{clearTimeout(timer)}
}
updateDownloads()

// Keep both the video and its poster off the initial load path.
const tour=$('#tour'), player=$('#tourPlayer'), watch=$('#watchTour')
watch.addEventListener('click',e=>{
  if(e.ctrlKey||e.shiftKey||e.altKey||e.metaKey||e.button!==0||!tour.showModal||!player.canPlayType('video/mp4'))return
  e.preventDefault()
  $('#tourError').hidden=true
  tour.showModal()
  player.poster=player.dataset.poster
  player.src=watch.href
  player.play().catch(error=>{
    if(tour.open && error.name==='NotSupportedError')$('#tourError').hidden=false
  })
})
player.addEventListener('error',()=>{
  if(tour.open && player.hasAttribute('src'))$('#tourError').hidden=false
})
$('#closeTour').onclick=()=>tour.close()
tour.onclick=e=>{if(e.target===tour)tour.close()}
tour.addEventListener('close',()=>{
  player.pause()
  player.removeAttribute('src')
  player.removeAttribute('poster')
  player.load()
  watch.focus({preventScroll:true})
})
