import*as o from"three";import{GLTFLoader as P}from"three/addons/loaders/GLTFLoader.js";import{MeshoptDecoder as C}from"three/addons/libs/meshopt_decoder.module.js";const p={uTime:{value:0},uTop:{value:1.9}},v=`
  uniform float uTime; uniform float uTop;
  float hash(float n) { return fract(sin(n * 12.9898) * 43758.5453); }
  float projector(float y) {
    float lines = 0.72 + 0.28 * smoothstep(0.25, 0.5, abs(fract(y * 70.0 - uTime * 0.6) - 0.5) * 2.0);
    float shimmer = 0.92 + 0.08 * sin(y * 9.0 - uTime * 2.3);
    return lines * shimmer * mix(1.12, 0.8, clamp(y / max(uTop, 0.1), 0.0, 1.0));
  }
  // glitch: where in this 6 s it happens, and for how long
  float glitchOn(float len) {
    float i = floor(uTime / 6.0), t = uTime - i * 6.0, at = 0.6 + hash(i) * 4.6;
    return step(at, t) * step(t, at + len);
  }
  float glitchSlice(float y) {
    float i = floor(uTime / 6.0);
    return step(abs(y - (0.15 + hash(i + 7.1) * uTop * 0.8)), 0.025 + hash(i + 3.3) * 0.07);
  }
  float glitchShift(float y) {
    float i = floor(uTime / 6.0), on = glitchOn(0.16);
    float c2 = 0.15 + hash(i + 11.7) * uTop * 0.8, w2 = 0.012 + hash(i + 2.9) * 0.03;
    float jump = step(0.5, hash(floor(uTime * 24.0)));            // the slice stutters while it's out
    float shake = (hash(floor(uTime * 40.0)) - 0.5) * 0.012;
    return on * (shake + (0.05 + hash(i + 5.5) * 0.07) * glitchSlice(y) * (0.5 + jump)
               - (0.03 + hash(i + 9.2) * 0.05) * step(abs(y - c2), w2));
  }
  float flicker() { return 1.0 - glitchOn(0.22) * (0.25 + 0.35 * hash(floor(uTime * 30.0))); }`,x=`
  varying vec3 vN; varying vec3 vV; varying float vY;
  ${v}
  void main() {
    vec4 mv = modelViewMatrix * vec4(position, 1.0), w = modelMatrix * vec4(position, 1.0);
    vY = w.y;
    mv.x += glitchShift(vY);
    vN = normalize(normalMatrix * normal); vV = -mv.xyz;
    gl_Position = projectionMatrix * mv;
  }`,S=`
  uniform vec3 uColor; uniform float uBase; uniform float uRim; uniform float uPow; uniform float uAlpha;
  varying vec3 vN; varying vec3 vV; varying float vY;
  ${v}
  void main() {
    float f = 1.0 - abs(dot(normalize(vN), normalize(vV)));
    float rim = pow(f, uPow);
    float p = projector(vY) * flicker(), sw = glitchOn(0.16) * glitchSlice(vY) * 0.35 * uAlpha;   // (a glitched slice lights up)
    gl_FragColor = vec4(uColor * ((uBase + rim * uRim) * p + sw * 1.1), (uBase + rim) * uAlpha * p + sw * 0.8);
  }`,g=(y,t,i,s,e)=>new o.ShaderMaterial({uniforms:{uColor:{value:new o.Color(y)},uBase:{value:t},uRim:{value:i},uPow:{value:s},uAlpha:{value:e},...p},vertexShader:x,fragmentShader:S,transparent:!0,depthWrite:!1,blending:o.AdditiveBlending,side:o.DoubleSide}),O="varying vec3 vN; varying vec3 vV; varying float vY; void main() { gl_FragColor = vec4(0.0235, 0.0627, 0.0941, 1.0); }",R=`
  varying vec3 vN; varying vec3 vV; varying float vY; varying vec3 vP;
  void main() {
    vec4 mv = modelViewMatrix * vec4(position, 1.0);
    vN = normalize(normalMatrix * normal); vV = -mv.xyz; vP = position;
    vY = (modelMatrix * vec4(position, 1.0)).y;
    gl_Position = projectionMatrix * mv;
  }`,F=`
  uniform vec3 uColor; uniform float uAlpha; varying float vY; varying vec3 vN; varying vec3 vV; varying vec3 vP;
  ${v}
  void main() {
    float h = clamp(vY / max(uTop, 0.1), 0.0, 1.0);
    float edge = pow(1.0 - abs(dot(normalize(vN), normalize(vV))), 2.0);
    float a = atan(vP.z, vP.x);
    float rays = pow(0.5 + 0.5 * sin(a * 7.0 + uTime * 0.35), 6.0) + 0.7 * pow(0.5 + 0.5 * sin(a * 11.0 - uTime * 0.22 + 1.7), 9.0);
    rays *= 0.6 + 0.4 * sin(uTime * 1.3 + a * 3.0);
    float al = uAlpha * (pow(1.0 - h, 2.2) * (0.25 + edge) + pow(1.0 - h, 1.1) * rays * 5.0) * flicker();
    gl_FragColor = vec4(uColor * al, al);
  }`,V="varying vec2 vP; void main() { vP = position.xy; gl_Position = projectionMatrix * modelViewMatrix * vec4(position, 1.0); }",L=`
  uniform vec3 uColor; uniform float uAlpha; varying vec2 vP;
  ${v}
  float band(float r, float c, float w) { float aa = fwidth(r) * 1.2; return smoothstep(w + aa, w, abs(r - c)); }
  void main() {
    float r = length(vP), a = atan(vP.y, vP.x) / 6.2831853 + 0.5;
    float glow = smoothstep(0.52, 0.0, r) * 0.3 + band(r, 0.43, 0.06) * 0.14;
    float rings = band(r, 0.36, 0.005) * 0.9 + band(r, 0.5, 0.006) * 1.0;
    float dashes = band(r, 0.472, 0.011) * step(0.45, fract(a * 72.0 + uTime * 0.6)) * 0.7;
    float arcs = band(r, 0.405, 0.008) * step(0.62, fract(a * 3.0 - uTime * 0.05)) * 0.9;
    float ticks = band(r, 0.522, 0.012) * step(fract(a * 36.0), 0.1) * 0.8;
    float big = band(r, 0.53, 0.022) * step(fract(a * 4.0), 0.012) * 1.2;
    float al = uAlpha * (glow + (rings + dashes + arcs + ticks + big) * 0.9) * flicker();
    gl_FragColor = vec4(uColor * al, al);
  }`,E=`
  attribute vec4 aSeed; uniform float uPx; varying float vA;
  ${v}
  void main() {
    float t = fract(aSeed.z + uTime * aSeed.w);
    float r = aSeed.y * (0.46 - 0.07 * t), a = aSeed.x + t * 1.4;
    vec4 mv = modelViewMatrix * vec4(cos(a) * r, t * uTop * 1.05, sin(a) * r, 1.0);
    vA = sin(t * 3.14159) * (1.0 - t * 0.6);
    gl_PointSize = uPx * (2.0 + aSeed.y * 2.0);
    gl_Position = projectionMatrix * mv;
  }`,z=`
  uniform vec3 uColor; uniform float uAlpha; varying float vA;
  void main() { float d = length(gl_PointCoord - 0.5); float al = uAlpha * vA * smoothstep(0.5, 0.1, d); gl_FragColor = vec4(uColor * al, al); }`,b=(y,t,i,s,e={})=>new o.ShaderMaterial({uniforms:{uColor:{value:new o.Color(t)},uAlpha:{value:i},...p,...e},vertexShader:s,fragmentShader:y,transparent:!0,depthWrite:!1,blending:o.AdditiveBlending,side:o.DoubleSide}),A=matchMedia("(prefers-reduced-motion: reduce)"),k=Math.PI*2/40,w=["head","torso","armL","armR","legL","legR"],j=["Armor_Undersuit","Armor_Torso","Armor_Arms","Armor_Legs","Armor_Helmet","backpack"],M={Armor_Undersuit:"m_qrt_mantis_undersuit_01",Armor_Torso:"m_kap_combat_light_core_02_01",Armor_Arms:"m_kap_combat_light_arms_01",Armor_Legs:"m_kap_combat_light_legs_01",Armor_Helmet:"m_kap_combat_light_helmet_02_01",backpack:"rrs_combat_light_backpack_01"},I="m_kap_combat_light_core_02_01";export class PilotViewer{constructor(t,i="pilot/pilot.glb"){this.el=t,this.scale=1,this.renderer=new o.WebGLRenderer({antialias:!0,alpha:!0,powerPreference:"default"}),this.renderer.setClearColor(0,0),t.appendChild(this.renderer.domElement),this.scene=new o.Scene,this.camera=new o.PerspectiveCamera(26,1,.05,50),this.pivot=new o.Group,this.scene.add(this.pivot),this.armor=g(8382207,.16,2.7,1.45,1),this.bodyMat={},this.boneMat={};for(const e of w)this.bodyMat[e]=g(8382207,.06,1.4,1.8,.85),this.boneMat[e]=g(16731231,.18,2.2,1.4,0);this.partObj={},this.partMesh={},this.hurt={};for(const[e,a]of[[1,16731231],[2,16747069],[3,16765503]]){const r=g(a,.3,1.2,1.6,.55),n=g(a,.45,1.6,1.3,.95);for(const h of[r,n])h.blending=o.NormalBlending,h.depthTest=!1;this.hurt[e]={body:r,bones:n}}this.fillMat=new o.ShaderMaterial({uniforms:{...p},vertexShader:x,fragmentShader:O}),this.injuries={},this.hidden={},this.tags=document.createElement("div"),this.tags.className="pinj",t.appendChild(this.tags),this.tags.addEventListener("click",e=>{const a=e.target.closest("[data-part]");a&&(this.hidden[a.dataset.part]=this.injuries[a.dataset.part],this.paintInjuries())}),this.addFloor(),this.rest=Math.PI+.3,this.yaw=this.rest,this.dirty=!0,this.raf=0,this.last=0,this.bindInput(),new ResizeObserver(()=>this.resize()).observe(t),document.addEventListener("visibilitychange",()=>this.kick()),this.resize(),this.loader=new P,this.loader.setMeshoptDecoder(C),this.pieces={},this.wantKit={...M},this.packAt={};const s=fetch("pilot/backpack_at.json").then(e=>e.json()).then(e=>{this.packAt=e}).catch(()=>{});Promise.all([this.loader.loadAsync(i),s]).then(([e])=>{this.setModel(e.scene),this.applyKit()}).catch(e=>console.warn("pilot hologram:",e)),A.addEventListener("change",()=>this.kick())}setKit(t){const i={};for(const e of j){if(!t){M[e]&&(i[e]=M[e]);continue}const a=t[e];a&&a.mesh&&a.ready?i[e]=a.mesh:a&&a.mesh&&(i[e]=this.pieces[e]&&this.pieces[e].mesh||null)}const s=JSON.stringify(i);s!==this.kitKey&&(this.kitKey=s,this.wantKit=i,this.applyKit())}applyKit(){if(this.model){for(const t of j){const i=this.wantKit[t]||null,s=this.pieces[t];if((s&&s.mesh)===i)continue;if(!i){s&&s.obj&&this.model.remove(s.obj),delete this.pieces[t],this.layers(),this.kick();continue}const e=this.pieces[t]={mesh:i,obj:s&&s.obj};this.loader.loadAsync("pilot/items/"+i+".glb").then(a=>{if(this.pieces[t]!==e)return;a.scene.traverse(n=>{n.isMesh&&(n.material=this.armor,n.renderOrder=2,n.frustumCulled=!1)}),this.solid(a.scene);let r=a.scene;t==="backpack"&&(r=new o.Group,r.name="pack_at",r.add(a.scene)),e.obj&&this.model.remove(e.obj),e.obj=r,this.model.add(r),this.hangPack(),this.layers(),this.kick()}).catch(()=>{})}this.hangPack()}}hangPack(){const t=this.pieces.backpack;if(!t||!t.obj||t.obj.name!=="pack_at")return;const i=e=>this.pieces[e]&&this.pieces[e].mesh,s=this.packAt[i("Armor_Torso")]||this.packAt[i("Armor_Undersuit")]||this.packAt[I];if(!s){t.obj.visible=!1;return}t.obj.visible=!0,t.obj.position.set(s[0],s[1],s[2]),t.obj.quaternion.set(s[3],s[4],s[5],s[6])}layers(){if(!this.model)return;const t=this.pieces.Armor_Undersuit&&this.pieces.Armor_Undersuit.obj;t&&t.traverse(i=>{/^us_/.test(i.name)&&(i.visible=!0)});for(const[i,s]of Object.entries(this.partMesh)){const e=!!t&&i!=="head";for(const[a,,,r]of s)r==="body"&&(a.visible=!e||this.injuries[i]!=null)}}addFloor(){const t=new o.Group,i=4176094,s=new o.Mesh(new o.CircleGeometry(.55,128),b(L,i,1.1,V));s.rotation.x=-Math.PI/2,s.position.y=.002,s.renderOrder=1,s.frustumCulled=!1,this.beam=new o.Mesh(new o.CylinderGeometry(.4,.5,1,96,1,!0),b(F,i,.1,R)),this.beam.renderOrder=6,this.beam.frustumCulled=!1;const e=90,a=new Float32Array(e*4);for(let h=0;h<e;h++)a.set([Math.random()*6.283,Math.sqrt(Math.random()),Math.random(),.05+Math.random()*.09],h*4);const r=new o.BufferGeometry;r.setAttribute("aSeed",new o.BufferAttribute(a,4)),r.setAttribute("position",new o.BufferAttribute(new Float32Array(e*3),3)),this.moteMat=b(z,10481407,.9,E,{uPx:{value:2}});const n=new o.Points(r,this.moteMat);n.renderOrder=7,n.frustumCulled=!1,t.add(s,this.beam,n),this.scene.add(t),this.floor=t}solid(t){const i=[];t.traverse(s=>{s.isMesh&&!s.userData.fill&&!s.userData.solid&&i.push(s)});for(const s of i){const e=new o.Mesh(s.geometry,this.fillMat);e.userData.fill=!0,e.frustumCulled=!1,e.renderOrder=0,s.add(e),s.userData.solid=!0}}setModel(t){t.traverse(e=>{if(!e.isMesh)return;let a=e;for(;a&&!/^(body|bones|armor)_/.test(a.name||"");)a=a.parent;const[r,n]=a?a.name.split("_"):["armor"];e.material=r==="bones"?this.boneMat[n]||this.boneMat.torso:r==="body"?this.bodyMat[n]||this.bodyMat.torso:this.armor,e.renderOrder=r==="bones"?3:r==="body"?1:2,e.frustumCulled=!1,r==="bones"&&n&&(this.partObj[n]=a),(r==="bones"||r==="body")&&n&&(this.partMesh[n]=this.partMesh[n]||[]).push([e,e.material,e.renderOrder,r])}),this.pivot.add(t),this.model=t;for(const e of Object.values(this.partMesh))for(const[a,,,r]of e)r==="body"&&this.solid(a);this.paintInjuries();const i=new o.Box3().setFromObject(t),s=i.getCenter(new o.Vector3);t.position.set(-s.x,-i.min.y,-s.z),this.height=i.max.y-i.min.y,p.uTop.value=this.height,this.beam.scale.y=this.height*1.05,this.beam.position.y=this.height*1.05/2,this.resize(),this.kick()}setHealth(){}setInjuries(t){t=t||{};const i=JSON.stringify(t);if(i!==this.injKey){this.injKey=i,this.injuries=t;for(const s of Object.keys(this.hidden))this.hidden[s]!==t[s]&&delete this.hidden[s];this.paintInjuries()}}paintInjuries(){for(const t of w){const i=this.injuries[t]!=null,s=i&&(this.hurt[this.injuries[t]]||this.hurt[1]);for(const[e,a,r,n]of this.partMesh[t]||[])e.material=i?n==="bones"?s.bones:s.body:a,e.renderOrder=i?n==="bones"?5:4:r}this.tags.innerHTML=w.filter(t=>this.injuries[t]!=null&&this.hidden[t]!==this.injuries[t]).map(t=>`<b data-part="${t}" class="t${this.injuries[t]}">T${this.injuries[t]}</b>`).join(""),this.layers(),this.kick()}placeTags(){const t=[...this.tags.children];if(!t.length||!this.model)return;const i=this.el.clientWidth,s=this.el.clientHeight,e=new o.Box3,a=new o.Vector3,r=f=>{e.setFromObject(f);let d=1/0,m=-1/0,l=0;for(let c=0;c<8;c++){a.set(c&1?e.max.x:e.min.x,c&2?e.max.y:e.min.y,c&4?e.max.z:e.min.z).project(this.camera);const u=(a.x+1)/2*i;d=Math.min(d,u),m=Math.max(m,u),l+=(1-a.y)/2*s/8}return[d,m,l]},[n,h]=r(this.model),T=(n+h)/2,_={l:[],r:[]};for(const f of t){const d=this.partObj[f.dataset.part];if(!d){f.style.display="none";continue}const[m,l,c]=r(d),u=(m+l)/2;_[u>T+8?"r":"l"].push([f,c])}for(const[f,d]of Object.entries(_)){d.sort((l,c)=>l[1]-c[1]);let m=-1/0;for(const[l,c]of d){const u=Math.max(c,m+24);m=u,l.style.display="",l.style.top=u+"px",l.style.left=f==="r"?h+6+"px":"",l.style.right=f==="l"?i-n+6+"px":""}}}bindInput(){let t=null;const i=this.renderer.domElement;i.style.touchAction="none",i.addEventListener("pointerdown",e=>{t={x:e.clientX,yaw:this.yaw},i.setPointerCapture(e.pointerId),this.dragging=!0,this.spinV=0}),i.addEventListener("pointermove",e=>{t&&(this.yaw=t.yaw+(e.clientX-t.x)/this.scale*.012,this.kick())});const s=()=>{t=null,this.dragging=!1,this.idleAt=performance.now(),this.kick()};i.addEventListener("pointerup",s),i.addEventListener("pointercancel",s)}setScale(t){this.scale=t,this.resize()}resize(){const t=this.el.clientWidth,i=this.el.clientHeight;if(!t||!i)return;this.renderer.setPixelRatio(Math.min(devicePixelRatio||1,1.5)),this.moteMat.uniforms.uPx.value=this.renderer.getPixelRatio()*Math.max(1,i/420),this.renderer.setSize(t,i,!1),this.camera.aspect=t/i;const s=Math.max(0,-parseFloat(getComputedStyle(this.el).marginBottom)||0),e=Math.max(1,i-s),a=(this.height||1.9)*1.12,r=a*i/e,n=r/2/Math.tan(o.MathUtils.degToRad(this.camera.fov/2)),h=a*.46-(r-a)/2;this.camera.position.set(0,h+a*.06,n),this.camera.lookAt(0,h,0),this.camera.updateProjectionMatrix(),this.kick()}kick(){this.dirty=!0,this.raf||(this.raf=requestAnimationFrame(t=>this.frame(t)))}frame(t){if(this.raf=0,document.hidden||!this.el.offsetParent)return;const i=!A.matches;if(i&&!this.dirty&&t-(this.drawn||0)<28){this.raf=requestAnimationFrame(r=>this.frame(r));return}this.dirty=!1,this.drawn=t,i&&(p.uTime.value=t/1e3);const s=Math.min(.1,(t-(this.last||t))/1e3);this.last=t;let e=!1;const a=i&&!Object.keys(this.injuries).length;if(!this.dragging)if(a)(!this.idleAt||t-this.idleAt>1500)&&(this.spinV=Math.min(k,(this.spinV||0)+s*k/2),this.yaw=(this.yaw+this.spinV*s)%(Math.PI*2));else{let r=Math.atan2(Math.sin(this.yaw-this.rest),Math.cos(this.yaw-this.rest));!this.idleAt&&Math.abs(r)>.002&&(this.idleAt=t-3e3),this.idleAt&&t-this.idleAt>3e3&&Math.abs(r)>.002?(r-=r*Math.min(1,s*4),e=Math.abs(r)>.002,this.yaw=this.rest+(e?r:0)):this.idleAt&&Math.abs(r)>.002&&(e=!0),this.spinV=0}this.pivot.rotation.y=this.yaw,this.renderer.render(this.scene,this.camera),this.placeTags(),e&&(this.dirty=!0),(e||i)&&(this.raf=requestAnimationFrame(r=>this.frame(r)))}}
