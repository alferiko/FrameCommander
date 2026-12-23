'use strict'
const $ = s => document.querySelector(s)
const all = s => [...document.querySelectorAll(s)]
const repo = 'https://github.com/alferiko/FrameCommander'
const english = Object.fromEntries(all('[data-i]').map(n=>[n.dataset.i,n.textContent]))
english.linuxDownload = 'Download for Linux'
english.previous = 'Previous screenshot'
english.next = 'Next screenshot'
english.expand = 'Enlarge screenshot'
english.close = 'Close'
const russian = {
  modules:'Модули',moduleTop:'Каталог сообщества',moduleTitle:'150 модулей для Steam Frame',
  twoClicks:'90 из них ставятся в два клика.',howTo:'Нажмите «Установить» и подтвердите выбор. После установки откроется инструкция по настройке модуля в гарнитуре.',
  moreMods:'Выберите VR-клавиатуру или видеоплеер. Сортируйте модули по звёздам GitHub или числу загрузок. Ещё 25 модулей устанавливаются через мастер, 35 — вручную.',
  moduleGuide:'Руководство по модулям',
  overview:'Обзор',download:'Скачать',start:'Первое подключение',latest:'Последний выпуск',
  lead:'Управляйте Steam Frame с компьютера. Запускайте игры, переносите файлы и следите за работой гарнитуры.',
  win:'Скачать для Windows',linuxDownload:'Скачать для Linux',all:'Все сборки',
  hint:'Windows x64  ·  Linux x86-64 Preview  ·  Русский и английский',
  inside:'Возможности Frame Commander',
  library:'Гарнитура и игры',libraryText:'Продолжите последнюю игру, проверьте заряд контроллеров и свободное место.',
  files:'Файловый менеджер',filesText:'Перетаскивайте файлы между ПК и гарнитурой, открывайте превью и меняйте права доступа.',
  network:'Показатели гарнитуры',networkText:'Следите за температурой и качеством Wi-Fi. Сравнивайте задержку и скорость соединений.',
  tools:'Трансляции и инструменты',toolsText:'Передавайте видео со звуком в OBS или Discord, сохраняйте клипы и создавайте резервные копии.',
  demo:'Windows · Пример данных',recommended:'Рекомендуем',
  setup:'Установщик Windows',setupText:'Проверит компоненты и предложит установить недостающие.',
  portableText:'Включает .NET 8. Нужен WebView2.',compact:'Компактная версия для Windows',
  compactText:'Нужны .NET Desktop 8, ASP.NET Core 8 и WebView2.',linuxText:'Включает .NET. Нужны GTK 3 и WebKitGTK 4.1.',
  sums:'Контрольные суммы SHA-256',build:'Сборка из исходников',
  step1:'Включите режим разработчика',one:'В гарнитуре откройте «Настройки → Система». Включите режим разработчика и задайте пароль пользователя в разделе «Разработчик».',
  step2:'Выберите подключение',two:'Используйте общую сеть Wi-Fi, сопряжённый адаптер Valve или кабель USB-C для передачи данных. Подключите кабель к заднему разъёму гарнитуры.',
  step3:'Подключитесь по SSH',three:'Укажите имя frame или IP гарнитуры, пользователя steamos и порт 22. При первом подключении сверьте отпечаток ключа сервера.',
  guide:'Читать руководство',credits:'Независимый проект сообщества. Не связан с Valve или Meta.',
  issues:'Сообщить об ошибке',notices:'Сторонние компоненты',previous:'Предыдущий скриншот',next:'Следующий скриншот',expand:'Увеличить скриншот',close:'Закрыть'
}
const linux = /Linux/i.test(navigator.platform) && !/Android/i.test(navigator.userAgent)
const primary = $('#primary')
if(linux){
  primary.dataset.file='linux'
  primary.href=$('.builds [data-file="linux"]').href
  primary.querySelector('span').dataset.i='linuxDownload'
  primary.querySelector('use').setAttribute('href','#downloadIcon')
}
const features=all('[data-screen]')
const viewer=$('#viewer'), image=$('#preview')
let lang, index=0
function select(i){
  index=(i+features.length)%features.length
  features.forEach((b,j)=>b.setAttribute('aria-pressed',j===index))
  all('#dots i').forEach((el,j)=>el.classList.toggle('selected',j===index))
  const item=features[index]
  image.src='assets/'+item.dataset.screen+'-'+lang+'.png'
  image.alt=item.querySelector('b').textContent
  if(viewer.open){
    $('#large').src=image.src
    $('#large').alt=image.alt
  }
}
function language(code){
  lang=code==='ru'?'ru':'en'
  document.documentElement.lang=lang
  const strings=lang==='ru'?russian:english
  for(const node of all('[data-i]'))node.textContent=strings[node.dataset.i]
  for(const button of all('[data-lang]'))button.setAttribute('aria-pressed',button.dataset.lang===lang)
  for(const [selector,key] of [['#closeViewer','close'],['#zoom','expand'],['.prev','previous'],['[data-step="1"]','next']])
    $(selector).setAttribute('aria-label',strings[key])
  $('#moduleImage').src='assets/modules-'+lang+'.png'
  $('#moduleImage').alt=strings.moduleTitle
  $('#moduleZoom').setAttribute('aria-label',strings.expand+' · '+strings.modules)
  $('#manual').href=repo+(lang==='ru'?'/blob/main/README.md':'#first-connection')
  select(index)
}
let choice
try { choice=localStorage.getItem('frame.language') } catch {}
language(choice || navigator.language.split('-')[0])
for(const b of all('[data-lang]'))b.onclick=()=>{
  language(b.dataset.lang)
  try { localStorage.setItem('frame.language',lang) } catch {}
}
features.forEach((button,i)=>button.onclick=()=>select(i))
for(const btn of all('[data-step]'))btn.onclick=()=>select(index+Number(btn.dataset.step))
$('#zoom').onclick=()=>{viewer.dataset.single='';viewer.showModal();select(index)}
$('#moduleZoom').onclick=()=>{
  viewer.dataset.single='yes'
  $('#large').src=$('#moduleImage').src
  $('#large').alt=$('#moduleImage').alt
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
