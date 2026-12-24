'use strict'
// This reader is specific to the embedded Companion Cube GLB. No external glTF references are followed.
const orbitCube=(()=>{
  async function asset(signal){
    if(typeof cubeBase64==='undefined'){
      const response=await fetch('companion_cube.glb',{signal})
      if(!response.ok)throw new Error(tr('about.couldNotLoadModel'))
      return response.arrayBuffer()
    }
    const base64=cubeBase64
    if(Uint8Array.fromBase64)return Uint8Array.fromBase64(base64).buffer
    const raw=atob(base64),bytes=new Uint8Array(raw.length)
    for(let i=0;i<raw.length;i++)bytes[i]=raw.charCodeAt(i)
    return bytes.buffer
  }

  function unpack(data){
    const header=new DataView(data)
    if(header.getUint32(0,true)!==0x46546c67||header.getUint32(4,true)!==2)throw new Error(tr('about.invalidGlbFormat'))
    const length=header.getUint32(12,true),start=28+length
    const model=JSON.parse(new TextDecoder().decode(new Uint8Array(data,20,length)))
    const offset=id=>start+(model.bufferViews[id].byteOffset||0)
    function values(index,width,Type=Float32Array){
      const a=model.accessors[index]
      return new Type(data,offset(a.bufferView)+(a.byteOffset||0),a.count*width)
    }
    // The two parent transforms cancel. All 27 parts are already in the same coordinate
    // system, with one material and tightly packed float attributes. Draw them in one pass.
    const parts=model.meshes.flatMap(m=>m.primitives)
    const total=get=>parts.reduce((sum,p)=>sum+model.accessors[get(p)].count,0)
    const vertices=new Float32Array(12*total(p=>p.attributes.POSITION))
    const indices=new Uint16Array(total(p=>p.indices))
    let base=0,end=0
    for(const part of parts){
      const a=part.attributes
      const attributes=[[a.POSITION,3],[a.NORMAL,3],[a.TANGENT,4],[a.TEXCOORD_0,2]]
      let dest=12*base
      for(const [id,width] of attributes){
        const src=values(id,width)
        for(let i=0;i<src.length;i+=width)
          for(let k=0;k<width;k++)vertices[dest+12*(i/width)+k]=src[i+k]
        dest+=width
      }
      for(const index of values(part.indices,1,Uint32Array))indices[end++]=base+index
      base+=model.accessors[a.POSITION].count
    }
    const material=model.materials[0],pbr=material.pbrMetallicRoughness
    const images=[pbr.baseColorTexture,pbr.metallicRoughnessTexture,material.normalTexture].map(t=>{
      const image=model.images[model.textures[t.index].source]
      const raw=new Uint8Array(data,offset(image.bufferView),model.bufferViews[image.bufferView].byteLength)
      return new Blob([raw],{type:image.mimeType})
    })
    return {vertices,indices,images}
  }

  const vertexSource=`#version 300 es
    layout(location=0) in vec3 position;
    layout(location=1) in vec3 normal;
    layout(location=2) in vec4 tangent;
    layout(location=3) in vec2 uv;
    uniform mat3 rotation;
    out vec2 texcoord;
    out mat3 surface;
    void main(){
      vec3 n=rotation*normal, t=rotation*tangent.xyz;
      surface=mat3(t,cross(n,t)*tangent.w,n);
      texcoord=uv;
      gl_Position=vec4((rotation*position)*vec3(.5,.5,-.5),1.);
    }`
  const fragmentSource=`#version 300 es
    precision highp float;
    uniform sampler2D albedo, orm, relief;
    in vec2 texcoord;
    in mat3 surface;
    out vec4 pixel;
    void main(){
      vec3 base=texture(albedo,texcoord).rgb;
      vec3 maps=texture(orm,texcoord).rgb;
      vec3 n=normalize(surface*(texture(relief,texcoord).xyz*2.-1.));
      vec3 light=normalize(vec3(-.48,.8,.86));
      vec3 rim=normalize(vec3(.8,.45,-.35));
      float key=max(dot(n,light),0.);
      float edge=max(dot(n,rim),0.);
      float spec=pow(max(0.,dot(n,normalize(light+vec3(0.,0.,1.)))),mix(90.,6.,maps.g));
      vec3 sky=mix(vec3(.38,.4,.48),vec3(.68,.75,.88),.5+.5*n.y);
      vec3 color=base*(sky+vec3(.93,.88,.85)*key+vec3(.28,.5,.75)*edge)*mix(.45,1.,maps.r);
      color+=mix(vec3(.22),base,maps.b)*spec*(1.-.7*maps.g);
      color+=vec3(.06,.12,.19)*pow(1.-clamp(n.z,0.,1.),3.);
      vec3 highlights=max(color-.62,vec3(0.));
      color=min(color,vec3(.62))+highlights/(1.+highlights/.38);
      pixel=vec4(pow(color,vec3(1./2.2)),1.);
    }`

  function renderer(canvas,mesh,bitmaps){
    const gl=canvas.getContext('webgl2',{alpha:true,antialias:true,powerPreference:'low-power'})
    if(!gl)throw new Error(tr('about.webgl2IsRequiredToDisplay'))
    const program=gl.createProgram(),textures=[]
    const vbo=gl.createBuffer(),ibo=gl.createBuffer(),vao=gl.createVertexArray()
    function dispose(){
      gl.bindVertexArray(null)
      gl.useProgram(null)
      gl.deleteVertexArray(vao)
      gl.deleteProgram(program)
      gl.deleteBuffer(vbo)
      gl.deleteBuffer(ibo)
      for(const texture of textures)gl.deleteTexture(texture)
    }
    try{
      for(const [kind,source] of [[gl.VERTEX_SHADER,vertexSource],[gl.FRAGMENT_SHADER,fragmentSource]]){
        const shader=gl.createShader(kind)
        gl.shaderSource(shader,source)
        gl.compileShader(shader)
        gl.attachShader(program,shader)
        gl.deleteShader(shader)
      }
      gl.linkProgram(program)
      if(!gl.getProgramParameter(program,gl.LINK_STATUS))throw new Error(gl.getProgramInfoLog(program))
      gl.useProgram(program)
      gl.bindVertexArray(vao)
      gl.bindBuffer(gl.ARRAY_BUFFER,vbo)
      gl.bufferData(gl.ARRAY_BUFFER,mesh.vertices,gl.STATIC_DRAW)
      gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER,ibo)
      gl.bufferData(gl.ELEMENT_ARRAY_BUFFER,mesh.indices,gl.STATIC_DRAW)
      let offset=0
      ;[3,3,4,2].forEach((width,i)=>{
        gl.enableVertexAttribArray(i)
        gl.vertexAttribPointer(i,width,gl.FLOAT,false,48,offset)
        offset+=width*4
      })
      const slots=['albedo','orm','relief']
      bitmaps.forEach((bitmap,i)=>{
        const texture=gl.createTexture()
        textures.push(texture)
        gl.activeTexture(gl.TEXTURE0+i)
        gl.bindTexture(gl.TEXTURE_2D,texture)
        gl.texImage2D(gl.TEXTURE_2D,0,i===0?gl.SRGB8_ALPHA8:gl.RGBA8,gl.RGBA,gl.UNSIGNED_BYTE,bitmap)
        gl.generateMipmap(gl.TEXTURE_2D)
        gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR_MIPMAP_LINEAR)
        gl.uniform1i(gl.getUniformLocation(program,slots[i]),i)
      })
      const matrix=gl.getUniformLocation(program,'rotation')
      gl.enable(gl.DEPTH_TEST)
      const count=mesh.indices.length
      return {dispose,draw(rotation){
        gl.viewport(0,0,canvas.width,canvas.height)
        gl.clear(gl.COLOR_BUFFER_BIT|gl.DEPTH_BUFFER_BIT)
        gl.uniformMatrix3fv(matrix,false,rotation)
        gl.drawElements(gl.TRIANGLES,count,gl.UNSIGNED_SHORT,0)
      }}
    }catch(e){dispose();throw e}
  }

  function rotation(yaw,pitch,roll){
    const c=Math.cos(yaw),s=Math.sin(yaw),a=Math.cos(pitch),b=Math.sin(pitch),r=Math.cos(roll),q=Math.sin(roll)
    return new Float32Array([r*c-q*b*s,q*c+r*b*s,-a*s, -q*a,r*a,b, r*s+q*b*c,q*s-r*b*c,a*c])
  }
  function axis(pos,velocity,extent,limit,dt){
    const next=pos+velocity*dt
    if(next<extent)return [extent,Math.abs(velocity)]
    if(next>limit-extent)return [limit-extent,-Math.abs(velocity)]
    return [next,velocity]
  }
  function animate(canvas,g,vertices,signal){
    const manual=!document.getElementById('dialog')
    let x=innerWidth*(manual ? .075 : .10),y=innerHeight*.28,vx=manual?-128:136,vy=113
    let yaw=-.84,pitch=.18,roll=.03,spin=.78,last=performance.now(),frame
    function tick(now){
      const dt=Math.max(0,Math.min(.05,(now-last)/1000))
      last=now
      yaw+=spin*dt;pitch+=.54*dt;roll+=.32*dt
      const m=rotation(yaw,pitch,roll)
      const size=Math.min(innerWidth*(manual ? .033 : .052),innerHeight*.077,68),side=Math.ceil(4*size)
      const pixels=Math.ceil(side*Math.min(2,devicePixelRatio))
      if(canvas.width!==pixels||canvas.style.width!==side+'px'){
        canvas.width=canvas.height=pixels
        canvas.style.width=canvas.style.height=side+'px'
      }
      // Project the vertices used by the shader so the rotating corners touch the walls.
      let hx=0,hy=0
      for(let i=0;i<vertices.length;i+=12){
        const a=vertices[i],b=vertices[i+1],c=vertices[i+2]
        hx=Math.max(hx,Math.abs(m[0]*a+m[3]*b+m[6]*c))
        hy=Math.max(hy,Math.abs(m[1]*a+m[4]*b+m[7]*c))
      }
      const ox=vx,oy=vy
      ;[x,vx]=axis(x,vx,hx*side/4,innerWidth,dt)
      ;[y,vy]=axis(y,vy,hy*side/4,innerHeight,dt)
      if(vx!==ox||vy!==oy)spin=-spin
      canvas.style.transform=`translate3d(${x-side/2}px,${y-side/2}px,0)`
      g.draw(m)
      frame=requestAnimationFrame(tick)
    }
    signal.addEventListener('abort',()=>{
      cancelAnimationFrame(frame)
      g.dispose()
      canvas.hidden=true
    },{once:true})
    tick(last)
    canvas.hidden=false
  }
  async function launch(canvas,signal){
    const data=await asset(signal)
    signal.throwIfAborted()
    const mesh=unpack(data),bitmaps=[]
    try{
      for(const image of mesh.images){
        bitmaps.push(await createImageBitmap(image,{colorSpaceConversion:'none',resizeWidth:1024,resizeHeight:1024,resizeQuality:'high'}))
        signal.throwIfAborted()
      }
      animate(canvas,renderer(canvas,mesh,bitmaps),mesh.vertices,signal)
    }finally{for(const bitmap of bitmaps)bitmap.close()}
  }
  return {launch,axis}
})()

;(()=>{
  const banner=document.getElementById('aboutBanner'),music=document.getElementById('themeSong')
  const box=document.getElementById('dialog'),canvas=document.getElementById('orbit')
  // Silhouette in the source banner's 2172 × 724 coordinates, including the spaces between claws.
  const contour=new Path2D(`M 164 629
    C 188 536 293 440 382 415 Q 391 395 428 387
    Q 403 353 416 286 Q 428 226 489 202 Q 561 109 680 88
    Q 760 3 931 61 Q 963 77 980 120 Q 1046 169 1075 304
    Q 1118 315 1114 351 L 1109 394 Q 1107 408 1095 419
    Q 1138 441 1137 470 Q 1171 519 1161 600 Q 1157 623 1145 603
    Q 1127 543 1087 513 Q 1064 519 1026 483 Q 978 525 901 537
    Q 892 599 881 588 L 862 541 Q 841 543 826 540
    Q 715 581 593 694 Q 578 707 584 685 Q 617 601 704 538
    Q 683 536 664 529 Q 653 558 634 545 Q 611 557 598 539
    Q 581 554 566 530 Q 554 534 546 521 Q 525 554 517 585
    Q 508 604 501 579 Q 489 537 506 484 L 488 469 Q 431 494 403 483
    Q 270 521 174 640 Q 158 652 164 629 Z`)
  const hit=document.createElement('canvas').getContext('2d')
  function onCrab(event){
    const r=banner.getBoundingClientRect()
    return r.width>0&&r.height>0&&hit.isPointInPath(contour,
      (event.clientX-r.left)*2172/r.width,(event.clientY-r.top)*724/r.height,'evenodd')
  }
  let flight=null
  music.volume=.4
  function stop(){
    flight?.abort()
    flight=null
    music.pause()
    if(music.readyState)music.currentTime=0
    box?.classList.remove('music')
  }
  let startedInside=true
  banner.addEventListener('pointerdown',event=>{startedInside=onCrab(event)})
  banner.addEventListener('click',async event=>{
    const activate=startedInside&&onCrab(event)
    startedInside=true
    if(!activate)return
    if(flight){stop();return}
    const controller=flight=new AbortController()
    try{
      const playing=music.play()
      // If WebGL is disabled, leave audio playback and the hidden stop action available.
      orbitCube.launch(canvas,controller.signal).then(()=>{
        if(!controller.signal.aborted)box?.classList.add('music')
      }).catch(error=>{if(!controller.signal.aborted)console.error(error)})
      await playing
    }catch(error){
      if(controller.signal.aborted)return
      stop()
      console.error(error)
    }
  })
  music.addEventListener('ended',stop)
  music.addEventListener('error',stop)
  canvas.addEventListener('webglcontextlost',event=>{event.preventDefault();stop()})
  box?.addEventListener('close',()=>{if(!box.open||banner.hidden)stop()})
  window.addEventListener('pagehide',stop)
  if(!box)window.addEventListener('keydown',e=>{if(e.key==='Escape')stop()})
})()
