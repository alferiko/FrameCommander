"""Access the current Steam UI's library over the SteamOS local UI channel.
No browser targets, credentials, cookies or scripts supplied by callers.
"""
import base64
import hashlib
import http.client
import json
import os
import re
import socket
import struct
import sys
import time
from urllib.parse import urlsplit

# Only public app metadata. Never return account information or Steam session state.
LIBRARY = r"""(()=>{
 const apps=globalThis.appStore?.allApps
 if(!apps)return null
 const rows=[]
 for(const app of apps){
   const id=Number(app.appid)
   if(!(id>0&&id<2147483648)||![1,2,8].includes(app.app_type))continue
   const info=app.steam_frame_compatibility
   const rank=app.steam_frame_compat_category??app.steam_frame_compatibility_category??info?.category??info??0
   rows.push([id,String(app.display_name||app.name||'').slice(0,320),Number(rank)||0])
 }
 return rows
})()"""

def target():
    conn=http.client.HTTPConnection("127.0.0.1",8080,timeout=3)
    try:
        conn.request("GET","/json/list")
        response=conn.getresponse()
        if response.status!=200:raise ValueError()
        for item in json.loads(response.read(2<<20)):
            if item.get("type")!="page" or item.get("title")!="SharedJSContext":continue
            if urlsplit(item["url"]).hostname!="steamloopback.host":continue
            path=urlsplit(item["webSocketDebuggerUrl"]).path
            if re.fullmatch(r"/devtools/page/[\w-]{1,128}",path):return path
        raise ValueError()
    finally:conn.close()

def request(expression=LIBRARY):
    path=target()
    with socket.create_connection(("127.0.0.1",8080),timeout=4) as sock, sock.makefile("rb") as wire:
        nonce=base64.b64encode(os.urandom(16)).decode()
        sock.sendall((f"GET {path} HTTP/1.1\r\nHost: 127.0.0.1:8080\r\nUpgrade: websocket\r\n"
                      f"Connection: Upgrade\r\nSec-WebSocket-Version: 13\r\nSec-WebSocket-Key: {nonce}\r\n\r\n").encode())
        if not wire.readline(1024).startswith(b"HTTP/1.1 101 "):raise ValueError()
        headers=http.client.parse_headers(wire)
        expected=base64.b64encode(hashlib.sha1((nonce+"258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode()).digest()).decode()
        if headers.get("Sec-WebSocket-Accept")!=expected:raise ValueError()
        def send(op,payload):
            key=os.urandom(4)
            count=len(payload)
            if count>6<<20:raise ValueError()
            header=(bytes((128|op,128|count)) if count<126 else struct.pack("!BBH",128|op,254,count)
                    if count<=65535 else struct.pack("!BBQ",128|op,255,count))
            sock.sendall(header+key+bytes(c^key[i%4] for i,c in enumerate(payload)))
        send(1,json.dumps(dict(id=1,method="Runtime.evaluate",params=dict(expression=expression,
            returnByValue=True,awaitPromise=True,silent=True,timeout=4000))).encode())
        data=bytearray()
        end=time.monotonic()+7
        while time.monotonic()<end:
            a,b=struct.unpack("BB",wire.read(2))
            if b&128:raise ValueError()
            size=b if b<126 else struct.unpack("!H",wire.read(2))[0] if b==126 else struct.unpack("!Q",wire.read(8))[0]
            if size+len(data)>16<<20:raise ValueError()
            body=wire.read(size)
            if len(body)!=size:raise ValueError()
            if a&15==9:
                send(10,body)
                continue
            if a&15 not in (0,1):raise ValueError()
            data.extend(body)
            if a&128:
                msg=json.loads(data)
                if msg.get("id")==1:return msg["result"]["result"]["value"]
                data.clear()
        raise TimeoutError()

def normalize(rows):
    if not isinstance(rows,list):raise ValueError()
    games={}
    for app,name,rank in rows:
        if type(app)!=int or not 0<app<2**31 or not isinstance(name,str):continue
        games[app]=dict(id=str(app),name=name.strip()[:320] or f"Steam {app}",rating=str(rank) if rank in (1,2,3) else "0")
    return list(games.values())

if __name__=="__main__":
    try:print(json.dumps(normalize(request()),ensure_ascii=False))
    except Exception:print(json.dumps({"error":"Откройте Steam на гарнитуре и дождитесь загрузки библиотеки."}))
