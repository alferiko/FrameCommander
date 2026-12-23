// The dashboard and the detailed storage report use the same binary units.
const format = (n, decimals = 1) => Number(n).toLocaleString(uiLocale,{maximumFractionDigits:decimals})
function size(n) {
  const k = n ? Math.min(4, Math.floor(Math.log(n)/Math.log(1024))) : 0
  return format(n/1024**k) + ' ' + [tr('format.b'),tr('format.kib'),tr('format.mib'),tr('format.gib'),tr('format.tib')][k]
}

// A trailing window smooths individual SFTP blocks without carrying a fast start
// through the whole batch. The native clock is paused while resolving conflicts.
function copyEstimator(){
  const samples=[{sent:0,elapsedMs:0}]
  return ({sent,elapsedMs,done,total})=>{
    const last=samples.at(-1)
    if(elapsedMs<last.elapsedMs||sent<last.sent)return null
    if(elapsedMs===last.elapsedMs&&samples.length>1)samples.pop()
    samples.push({sent,elapsedMs})
    while(samples.length>2 && samples[1].elapsedMs<=elapsedMs-4000)samples.shift()
    const first=samples[0],ms=elapsedMs-first.elapsedMs
    if(ms<250||!sent)return null
    const rate=(sent-first.sent)*1000/ms
    return {rate,seconds:rate>0?Math.ceil(Math.max(0,total-done)/rate):null}
  }
}
function copyDuration(seconds){
  if(seconds==null)return tr('files.calculating')
  const h=Math.floor(seconds/3600),m=Math.floor(seconds/60)%60,s=seconds%60
  const mins=m+' '+tr('app.min'),secs=s+' '+tr('files.second')
  if(h)return h+' '+tr('files.hour')+(m?' '+mins:'')
  return m?mins+(s?' '+secs:''):secs
}
