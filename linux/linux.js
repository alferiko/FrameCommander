'use strict'
window.frameBridge = new EventTarget()
window.frameBridge.postMessage = value => window.webkit.messageHandlers.commander.postMessage(JSON.stringify(value))
window.frameBridge.deliver = data => window.frameBridge.dispatchEvent(new MessageEvent('message', {data}))
document.documentElement.classList.add('linux')
