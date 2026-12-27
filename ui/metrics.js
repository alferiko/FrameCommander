'use strict'
// Linux units, SM8650 thermal zone names and known Frame board labels are documented in SSH.md.
// Only decorate the view. Keep the driver's identifier and path for search and troubleshooting.
const generalMetrics = {
  cpu:[tr('metrics.cpuLoad'),tr('metrics.timeAcrossAllCpuCoresExcluding')],
  'temp.cpu.max':[tr('metrics.cpuTemperature'),tr('metrics.cpuTemperatureDetail')],
  'gpu.estimate':[tr('metrics.estimatedGpuLoad'),tr('metrics.gpuTimeForVisibleDrmProcesses')],
  ram:[tr('app.ram'),tr('metrics.percentageOfRamTheSystemCannot')],
  'ram.used':[tr('metrics.ramInUse'),tr('metrics.totalMemoryMinusAvailableMemory')],
  swap:[tr('metrics.swapUsage'),tr('metrics.percentageOfSwapSpaceInUse')],
  'swap.used':[tr('metrics.swapInUse'),tr('metrics.dataStoredInSwapSpace')],
  'psi.cpu':[tr('metrics.cpuPressure'),tr('metrics.cpuPressureDescription')],
  'psi.memory':[tr('metrics.memoryPressure'),tr('metrics.memoryPressureDescription')],
  'psi.io':[tr('metrics.iOPressure'),tr('metrics.ioPressureDescription')]
}
const batteryMetrics = {
  capacity:[tr('metrics.batteryLevel'),tr('metrics.remainingChargeAsAPercentageOf')],
  temp:[tr('metrics.batteryTemperature'),tr('metrics.batteryTemperatureReportedByTheController')],
  voltage_now:[tr('metrics.batteryVoltage'),tr('metrics.currentVoltageAtTheBatteryTerminals')],
  current_now:[tr('metrics.batteryCurrent'),tr('metrics.batteryCurrentTheDriverDeterminesThe')],
  power_now:[tr('metrics.batteryPower'),tr('metrics.chargingOrDischargingPowerReportedBy')],
  cycle_count:[tr('metrics.batteryCycles'),tr('metrics.totalCyclesRecordedByTheController')],
  time_to_empty_now:[tr('metrics.timeToEmpty'),tr('metrics.estimatedBatteryLifeUnderCurrentLoad')],
  time_to_full_now:[tr('metrics.timeToFull'),tr('metrics.estimatedTimeToFullChargeAt')]
}
const sensorUnits = {'°C':tr('app.temperature'),[tr('metrics.w')]:tr('metrics.power'),[tr('metrics.v')]:tr('metrics.voltage'),[tr('metrics.a')]:tr('metrics.current'),[tr('metrics.rpm')]:tr('metrics.fanSpeed'),[tr('app.mhz')]:tr('metrics.frequency'),'%':tr('app.load')}

const wifiMetrics={
  quality:[tr('metrics.signalQuality'),tr('metrics.estimatedSignalStrengthAsAPercentage')],
  signal:[tr('metrics.signalStrength'),`${tr('metrics.receivedSignalStrengthRssiAReading')} −${tr('metrics.45DbmIsStrongerThan')} −${tr('metrics.75Dbm')}`],
  noise:[tr('metrics.noiseFloor'),`${tr('metrics.latestNoiseMeasurementOnTheCurrent')} −${tr('metrics.95DbmIsQuieterThan')} −${tr('metrics.80Dbm')}`],
  snr:[tr('metrics.signalToNoiseRatio'),tr('metrics.differenceBetweenSignalAndBackgroundNoise')],
  busy:[tr('metrics.channelUtilization'),tr('metrics.timeTheChannelWasBusyDuring')],
  average:[tr('metrics.averageSignal'),tr('metrics.signalLevelAveragedByTheDriver')],
  rx:[tr('metrics.receiveRate'),tr('metrics.receiveLinkRateActualDownloadSpeeds')],
  tx:[tr('metrics.transmitRate'),tr('metrics.transmitLinkRateActualUploadSpeeds')],
  rate:[tr('metrics.linkSpeed'),tr('metrics.linkSpeedReportedByTheWindows')],
  retry:[tr('metrics.retries'),tr('metrics.transmissionRetriesPerSecondAnIncrease')],
  failed:[tr('metrics.transmitErrors'),tr('metrics.averageFramesPerSecondThatCould')],
  fcs:[tr('metrics.receiveErrors'),tr('metrics.framesReceivedPerSecondWithAn')],
  frequency:[tr('metrics.channelFrequency'),tr('metrics.wiFiChannelFrequencyReportedBy')],
  width:[tr('metrics.channelWidth'),tr('metrics.bandwidthUsedByThisConnectionWider')]
}
// Keep one history for the CPU maximum, even when the hottest core changes.
// Only use readings in this packet. Never substitute PMIC, battery or GPU heat.
function cpuTemperature(metrics){
  let peak=null
  for(const [,raw,unit,value,kind,source] of metrics){
    if(kind!=='temp'||unit!=='°C'||!Number.isFinite(value)||source.includes('/power_supply/'))continue
    const name=raw.split(' · ').at(-1)
    if(!/^cpu(?:ss[-_]?\d*|[-_]?\d+(?:[-_]?(?:top|middle|bottom))?)?(?:[-_]?thermal)?$/i.test(name))continue
    if(!peak||value>peak[3])peak=['temp.cpu.max','cpu-max',unit,value,kind,source]
  }
  return peak
}

const wifiThermal = raw=>raw==='pcba_at_wifi'||raw.split(' · ').some(name=>
  /^(?:ath1[12]k|iwlwifi|wifi|wi-fi|wlan|wcss)(?:[-_]?hwmon)?(?:[-_]?\d+)?(?:[-_]?thermal)?$/i.test(name))
function temperatureName(raw) {
  const clean=raw.toLowerCase().replaceAll('_','-').replace(/-?thermal$/,'')
  const zone=clean.replaceAll('-','')
  const n=zone.match(/\d+$/)?.[0]??''
  const pos=n?` ${tr('metrics.zone')} `+n:''
  const core=clean.match(/^cpu-?(\d+)(?:-?(top|middle|bottom))?$/)
  if(core){
    const part={top:tr('metrics.top'),middle:tr('metrics.middle'),bottom:tr('metrics.bottom')}[core[2]]
    return [`${tr('metrics.cpuCore')} `+core[1]+(part?' · '+part:''),`${tr('metrics.temperatureMeasuredOnCore')} `+core[1]+(part?' ('+part+').':'.')]
  }
  if(/^cpuss\d*$/.test(zone)) return [tr('metrics.cpuCluster')+pos,tr('metrics.cpuSubsystemTemperatureTheNumberIndicates')]
  if(/^(gpuss|gpu|gfx|adreno)\d*$/.test(zone)) return [tr('app.graphicsProcessor')+pos,tr('metrics.temperatureOfTheGraphicsProcessingArea')]
  if(/^(ddr|ddrss|dram|memory)\d*$/.test(zone)) return [tr('metrics.ddrMemory')+pos,tr('metrics.temperatureNearSystemMemory')]
  if(/^nsphvx\d*$/.test(zone)) return [`${tr('metrics.npuVectorUnit')} `+n,tr('metrics.temperatureOfTheHvxVectorProcessor')]
  if(/^nsphmx\d*$/.test(zone)) return [`${tr('metrics.npuMatrixUnit')} `+n,tr('metrics.temperatureOfTheHmxMatrixProcessor')]
  if(/^(nsp|npu)\d*$/.test(zone)) return [tr('metrics.neuralProcessor')+pos,tr('metrics.neuralNetworkAcceleratorTemperature')]
  if(/^aoss\d*$/.test(zone)) return [tr('metrics.alwaysOnSubsystem')+pos,tr('metrics.temperatureOfTheAossSubsystemThat')]
  if(/^(camera|camss|isp)\d*$/.test(zone)) return [tr('metrics.cameraProcessing')+pos,tr('metrics.temperatureOfTheChipAreaProcessing')]
  if(/^(video|vcodec|venus)\d*$/.test(zone)) return [tr('metrics.videoCodec')+pos,tr('metrics.hardwareVideoProcessorTemperature')]
  if(/^modem\d*$/.test(zone)) return [tr('metrics.modem')+pos,tr('metrics.temperatureOfTheModemBlockThis')]
  if(wifiThermal(raw)) return [tr('metrics.headsetWiFiTemperature')+pos,tr('metrics.temperatureOfTheBuiltInSteam')]
  if(/^(max1720|battery|batt)/.test(zone)) return batteryMetrics.temp
  if(/^pm[a-z]*\d{4}/.test(zone)) return [`${tr('metrics.powerGroup')} `+clean.toUpperCase(),tr('metrics.powerManagementChipPmicTemperature')]
  if(/^(soc|cpu)\d*$/.test(zone)) return [tr('metrics.processorModule')+pos,tr('metrics.chipTemperatureReportedByTheDriver')]
}

const iioChannels = {
  display_left_therm:tr('metrics.iioLeft'),
  display_right_therm:tr('metrics.iioRight'),
  battery_temp:tr('metrics.iioBattery'),
  pcba_at_40pin_connector:tr('metrics.iioConnector'),
  pcba_at_fan_exhaust:tr('metrics.iioExhaust'),
  pcba_at_flash:tr('metrics.iioFlash'),
  pcba_at_heat_sink_fins:tr('metrics.iioFins'),
  pcba_at_nrf:tr('metrics.iioNrf'),
  pcba_at_wifi:tr('metrics.iioWifi'),
  pm8550b_chg_temp:tr('metrics.iioCharger'),
  pmk8550_xo_therm:tr('metrics.iioCrystal')
}
function iioName(raw){
  if(Object.hasOwn(iioChannels,raw)){
    const detail=raw.startsWith('pcba_at_')?tr('metrics.iioBoard'):
      raw.startsWith('display_')?tr('metrics.iioDisplay'):tr('metrics.iioSensor')
    return [iioChannels[raw],detail]
  }
  const chip=raw.match(/^(pm[a-z]*\d{4}[a-z]*(?:_[a-z]+)?)_die_temp$/i)
  if(chip)return [chip[1].replaceAll('_',' ').toUpperCase()+tr('metrics.iioDie'),tr('metrics.iioDieDetail')]
  return ['IIO · '+raw,tr('metrics.iioSensor')]
}
// Match only the stable IDs sent by known drivers. Never infer units from a label.
const driverMetrics=new Set([
  'battery.charge_now','battery.charge_full','battery.charge_full_design','battery.wear',
  'battery.voltage_avg','battery.voltage_ocv','battery.current_avg','battery.cell1','battery.cell2',
  'battery.imbalance','battery.die','battery.health','battery.protection',
  'usb.mode','usb.checks','usb.voltage','usb.limit','usb.power_role','usb.data_role','usb.pd',
  'fan.pwm','fan.freq','fan.alarm','hall.temp','optical.lux','optical.proximity','optical.ipd',
  'optical.vsync','ufs.eol','ufs.lifeA','ufs.lifeB','ufs.critical','gem.resident'
])
function driverLabel(key,suffix=''){
  return [tr('sensor.'+key)+suffix,tr('sensor.'+key+'.hint')]
}
function opticalReadings(hmd,now){
  // SteamVR is polled separately, at most once per 15 s during steady monitoring.
  const rows=[]
  if(!hmd?.sampledAt || now-hmd.sampledAt>30000)return rows
  if(Number.isFinite(hmd.ipdMm))
    rows.push(['optical.ipd','IPD','мм',hmd.ipdMm,'system','SteamVR · Prop_UserIpdMeters_Float'])
  if(Number.isFinite(hmd.vsyncToPhotonsMs))
    rows.push(['optical.vsync','VSync','мс',hmd.vsyncToPhotonsMs,'system','SteamVR · Prop_SecondsFromVsyncToPhotons_Float'])
  return rows
}

// These readings have dedicated locations even when an older profile pinned them.
const storageIds=['ufs.lifeA','ufs.lifeB','ufs.eol','ufs.critical']
const detailOnly=new Set([...storageIds,'battery.wear'])
function storageText(id,value){
  if(!Number.isInteger(value))return ''
  if(id==='ufs.critical')return value>=0?format(value):''
  if(id==='ufs.eol')return value>=1&&value<=3?tr('sensor.status.'+['','normal','warning','critical'][value]):''
  if(id!=='ufs.lifeA'&&id!=='ufs.lifeB')return ''
  // JEDEC reports consumed life in ten-point bands. Reverse both ends of the interval.
  if(value===11)return tr('sensor.status.exceeded')
  if(value<1||value>10)return ''
  const low=100-value*10
  return low+'–'+(low+10)+' %'
}

// A mask or status code should not become a numeric graph.
function indicator(m,value){
  const text=key=>tr('sensor.status.'+key)
  const flags=keys=>keys.filter((_,bit)=>value & (1<<bit)).map(key=>key==='I²C'?key:text(key)).join(' · ')
  switch(m.id){
    case 'battery.protection':return text(value?'alerts':'clear')
    case 'battery.health':return text(value?'warning':'normal')
    case 'usb.checks':return value?flags(['input','temperature','battery','control','low','high','die','cold','hot']):text('normal')
    case 'usb.mode':case 'usb.power_role':case 'usb.data_role':return text(m.raw)
    case 'usb.pd':return 'PD '+m.raw
    case 'fan.alarm':return value?flags(['I²C','rpm','tach','supply']):text('clear')
    default:return null
  }
}
function sensorText(m,value,digits=2,withUnit=true){
  if(m.id.startsWith('cooling.'))return withUnit?value+' / '+m.raw:String(value)
  if(/MCS$/.test(m.unit))return m.unit+' '+value
  if(m.id.startsWith('battery.cell'))digits=4
  if(m.id==='optical.vsync'||m.id==='battery.imbalance')digits=3
  return measurementText(value,m.unit,digits,withUnit)
}
function metricName(id,raw,unit,kind,source){
  if(driverMetrics.has(id))return driverLabel(id)
  if(id.startsWith('ceiling.'))return driverLabel('ceiling',' · '+raw)
  if(id.startsWith('cooling.'))return driverLabel('cooling',' · '+(id==='cooling.wifi'?'Wi-Fi':id.slice(8).toUpperCase()))
  if(id.startsWith('iio.'))return iioName(raw)
  if(raw==='Согласованное напряжение USB')return [tr('metrics.usbNegotiated'),tr('metrics.usbNegotiatedHint')]
  if(Object.hasOwn(generalMetrics,id)) return generalMetrics[id]
  if(kind==='wifi'){
    const key=id.split('.').at(-1)
    if(['ack','beacon','txMcs','txNss','rxMcs','rxNss','bssLoad'].includes(key))return driverLabel('wifi.'+key,' · '+raw)
    if(/^chain[1-8]$/.test(key))return driverLabel('wifi.chain',' '+key.at(-1)+' · '+raw)
    if(Object.hasOwn(wifiMetrics,key)){
      const [name,detail]=wifiMetrics[key]
      const pc=id.startsWith('wifi.valve.')
      return [name+' · '+(pc?'Valve':raw),pc&&key==='retry'
        ?tr('metrics.framesPerSecondSuccessfullySentBy'):detail]
    }
  }
  if(/^cpu\d+$/.test(id)) return [`${tr('metrics.coreLoad')} `+id.slice(3),tr('metrics.percentageOfTimeACpuCore')]
  if(source.includes('/power_supply/')){
    const prop=source.split('/').at(-1).replace(/^(time_to_\w+)_avg$/, '$1_now')
    if(Object.hasOwn(batteryMetrics,prop)){
      const [label,detail]=batteryMetrics[prop]
      const battery=source.split('/').at(-2)
      if(prop==='current_now' && battery.startsWith('max1720')) return [label,tr('metrics.positiveCurrentMeansChargingNegativeMeans')]
      return [label+(/^(max1720|BAT0|battery)/i.test(battery)?'':' · '+battery),detail]
    }
  }
  if(source.endsWith('/scaling_cur_freq')){
    const cores=raw.replace(/^CPU /,'')
    return [`${tr('metrics.cpuClock')} `+cores,tr('metrics.cpuClusterFrequencyFromCpufreqThe')]
  }
  if(source.includes('/devfreq/')){
    const gpu=/gpu|adreno|kgsl/i.test(raw)
    const name=gpu?'GPU':/ddr|memlat/i.test(raw)?tr('metrics.memory'):raw
    return kind==='clock'?[`${tr('metrics.frequency')} `+name,tr('metrics.currentDeviceFrequencyReportedByDevfreq')]:
      [`${tr('metrics.load')} `+name,tr('metrics.deviceUtilizationReportedByDevfreq')]
  }
  if(id.startsWith('gpu.') || source.endsWith('/gpu_busy_percent')) return [tr('metrics.gpuLoad'),tr('metrics.percentageOfTimeTheGpuWas')]
  if(source.endsWith('/mem_busy_percent')) return [tr('metrics.gpuMemoryLoad'),tr('metrics.graphicsMemoryControllerUtilization')]
  if(source.endsWith('/mem_info_vram_used')) return [tr('metrics.videoMemory'),tr('metrics.videoMemoryOccupiedByGraphicsData')]
  if(id.startsWith('net.')){
    const nic=id.slice(4,id.lastIndexOf('.'))
    const name=/^wl/.test(nic)?'Wi-Fi · '+nic:/^en|^eth/.test(nic)?'Ethernet':nic
    return [(id.endsWith('.0')?tr('metrics.receive'):tr('metrics.send'))+' · '+name,`${tr('metrics.transferRateOn')} `+nic+`, ${tr('metrics.includingSshTraffic')}`]
  }
  if(id.startsWith('disk./')) return [source.startsWith('/home/')?tr('metrics.mainPartition'):`${tr('metrics.partition')} `+source.split('/').at(-1),`${tr('metrics.percentageOfSpaceInUseOn')} `+source+'.']
  if(id.startsWith('disk.')) return [raw,id.endsWith('.12')?tr('metrics.percentageOfTimeTheDriveSpent'):tr('metrics.driveTransferRateBetweenSamples')]
  const [chip,tag]=raw.split(' · ')
  if(kind==='temp'){
    const known=(tag && temperatureName(tag)) || temperatureName(chip)
    if(known) return known
    const index=source.match(/thermal_zone(\d+)/)?.[1]
    return [index?`${tr('metrics.thermalZone')} `+index:`${tr('metrics.temperature')} `+(tag||chip),raw+` ${tr('metrics.theDriverDoesNotSpecifyThe')}`]
  }
  const measurement=source.split('/').at(-1)
  if(unit===tr('metrics.rpm')) return [`${tr('metrics.fan')} `+(measurement.match(/\d+/)?.[0]||''),tr('metrics.coolingFanSpeed')]
  if(unit===tr('metrics.w') && tag){
    const line=tag.toLowerCase().replace(/[-_ ]/g,'')
    if(line==='vph') return [tr('metrics.systemPower'),tr('metrics.powerOnTheHeadsetSMain')]
    if(line==='gfx') return [tr('metrics.gpuPower'),tr('metrics.graphicsProcessorPowerOnTheGfx')]
    if(/^apc\d+$/.test(line)) return [`${tr('metrics.cpuPowerCluster')} `+line.slice(3),`${tr('metrics.powerSupplyToCpuCluster')} `+tag.toUpperCase()+'.']
    if(/^nsp\d+$/.test(line)) return [`${tr('metrics.npuPowerRail')} `+line.slice(3),`${tr('metrics.neuralProcessorPowerOnRail')} `+tag.toUpperCase()+'.']
  }
  const name=measurement.startsWith('humidity')?tr('metrics.humidity'):sensorUnits[unit]||tr('metrics.reading')
  return [name+' · '+(tag||chip),raw+` ${tr('metrics.linuxDriverChannelExactComponentUnknown')}`]
}
