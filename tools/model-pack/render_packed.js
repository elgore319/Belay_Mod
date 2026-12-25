// Renders a packed model (.crewmodel from glb_to_crew.py) in its rest pose, with the same camera, lights and
// pixel filtering as tools/avatar-preview/render.js, so it can sit next to the built-in climber.
//   THREE_PATH=.../three.min.js node render_packed.js model.crewmodel out.png
// VIEWS='[[angle,"label"],...]' (default front, 3/4, back), VIEW_W/VIEW_H, CAM="distance,height,lookHeight", FLAT=1.
// The model is turned to face the same way as the climber (from its leg bones, like GameModelAvatar does)
// and scaled to the climber's 1.8 m design height.
const fs = require('fs');
const zlib = require('zlib');
const path = require('path');
const { chromium } = require('playwright');

const threePath = process.env.THREE_PATH || path.join(path.dirname(require.resolve('three')), 'three.min.js');
const [src, out] = [process.argv[2], process.argv[3] || 'packed.png'];

function readModel(file) {
  const raw = fs.readFileSync(file);
  if (raw.toString('ascii', 0, 4) !== 'CRWM') throw new Error('not a packed model');
  const b = zlib.inflateRawSync(raw.subarray(8));
  let o = 0;
  const i32 = () => { const v = b.readInt32LE(o); o += 4; return v; };
  const f32 = () => { const v = b.readFloatLE(o); o += 4; return v; };
  const str = () => { const n = i32(); const s = b.toString('utf8', o, o + n); o += n; return s; };
  const floats = n => { const a = new Float32Array(n); for (let k = 0; k < n; k++) a[k] = f32(); return a; };
  const name = str(); f32();
  const bones = [];
  for (let k = i32(); k > 0; k--) {
    bones.push({ name: str(), parent: i32(), pos: floats(3), rot: floats(4), scale: floats(3), bind: floats(16) });
  }
  const n = i32();
  const pos = floats(n * 3), nrm = floats(n * 3), uv = floats(n * 2);
  o += n * 4 + n * 16; // bone indices and weights: not needed for the rest pose
  const idx = new Uint32Array(i32()); for (let k = 0; k < idx.length; k++) idx[k] = i32();
  const w = i32(), h = i32();
  const tex = Buffer.from(b.subarray(o, o + w * h * 4));
  return { name, bones, pos, nrm, uv, idx, w, h, tex: tex.toString('base64') };
}

const views = process.env.VIEWS ? JSON.parse(process.env.VIEWS) : [[200, 'Front'], [245, '3/4'], [20, 'Back']];

(async () => {
  const model = readModel(src);
  const browser = await chromium.launch({ args: ['--use-gl=swiftshader', '--enable-unsafe-swiftshader'] });
  const W = Number(process.env.VIEW_W || 720), H = Number(process.env.VIEW_H || 1240);
  const tab = await browser.newPage({ viewport: { width: W * views.length, height: H } });
  await tab.setContent('<html><body style="margin:0;background:#16171a"><canvas id="c"></canvas></body></html>');
  await tab.addScriptTag({ path: threePath });
  const cam = (process.env.CAM || '4.3,1.35,1.02').split(',').map(Number);
  const flat = process.env.FLAT === '1';
  // SELFLIT=1: lit mostly by its own texture, like the mod's materials in the game's dark levels.
  const selfLit = process.env.SELFLIT === '1';
  await tab.evaluate(({ m, views, W, H, cam, flat, selfLit }) => {
    const renderer = new THREE.WebGLRenderer({ canvas: document.getElementById('c'), antialias: true });
    renderer.setSize(W * views.length, H);
    renderer.setScissorTest(true);
    const bytes = Uint8Array.from(atob(m.tex), c => c.charCodeAt(0));
    const tex = new THREE.DataTexture(bytes, m.w, m.h, THREE.RGBAFormat);
    tex.magFilter = THREE.NearestFilter; tex.minFilter = THREE.NearestFilter;
    tex.colorSpace = THREE.SRGBColorSpace; tex.needsUpdate = true; // rows are bottom-up, as Unity reads them
    const g = new THREE.BufferGeometry();
    // Unity (left-handed) to three (right-handed): mirror z, as render.js does, and flip the winding back.
    const p = Float32Array.from(m.pos), n = Float32Array.from(m.nrm);
    for (let k = 2; k < p.length; k += 3) { p[k] = -p[k]; n[k] = -n[k]; }
    const idx = Uint32Array.from(m.idx);
    for (let k = 0; k < idx.length; k += 3) { const t = idx[k + 1]; idx[k + 1] = idx[k + 2]; idx[k + 2] = t; }
    g.setAttribute('position', new THREE.BufferAttribute(p, 3));
    g.setAttribute('normal', new THREE.BufferAttribute(n, 3));
    g.setAttribute('uv', new THREE.BufferAttribute(Float32Array.from(m.uv), 2));
    g.setIndex(new THREE.BufferAttribute(idx, 1));
    // Bone world positions (Unity space) to find the facing.
    const world = [];
    m.bones.forEach((b, k) => {
      const mat = new THREE.Matrix4().compose(new THREE.Vector3(...b.pos), new THREE.Quaternion(...b.rot), new THREE.Vector3(...b.scale));
      world[k] = b.parent >= 0 ? world[b.parent].clone().multiply(mat) : mat;
    });
    const at = name => { const k = m.bones.findIndex(b => b.name === name); return new THREE.Vector3().setFromMatrixPosition(world[k]); };
    const across = at('UpperLeg.R').sub(at('UpperLeg.L'));
    const yaw = Math.atan2(across.x, across.z) - Math.PI / 2; // right leg should point to +x (Unity), then facing is +z
    const mesh = new THREE.Mesh(g, new THREE.MeshLambertMaterial({ map: tex, side: THREE.DoubleSide, emissive: selfLit ? 0xffffff : 0x000000, emissiveMap: selfLit ? tex : null, emissiveIntensity: 0.55 }));
    g.computeBoundingBox();
    const bb = g.boundingBox, s = 1.8 / (bb.max.y - bb.min.y);
    const holder = new THREE.Group();
    mesh.position.y = -bb.min.y;
    holder.add(mesh);
    holder.rotation.y = -yaw; // in three's mirrored space a Unity yaw turns the other way
    holder.scale.setScalar(s);
    views.forEach(([angle], i) => {
      const scene = new THREE.Scene();
      scene.background = new THREE.Color(flat ? 0x8a8a8a : 0x16171a);
      scene.add(new THREE.HemisphereLight(0xc8ccd6, 0x2a2420, selfLit ? 0.25 : 1.6));
      if (flat) scene.add(new THREE.AmbientLight(0xffffff, 2.2));
      const key = new THREE.DirectionalLight(0xffffff, selfLit ? 0.3 : 1.4); key.position.set(-2, 3, 3); scene.add(key);
      const rim = new THREE.DirectionalLight(0x99aaff, 0.6); rim.position.set(2, 2, -3); scene.add(rim);
      if (!flat) {
        const floor = new THREE.Mesh(new THREE.CircleGeometry(0.6, 32), new THREE.MeshStandardMaterial({ color: 0x24262b }));
        floor.rotation.x = -Math.PI / 2; scene.add(floor);
      }
      scene.add(holder);
      const camera = new THREE.PerspectiveCamera(30, W / H, 0.1, 50);
      const a = angle * Math.PI / 180;
      camera.position.set(Math.sin(a) * cam[0], cam[1], Math.cos(a) * cam[0]);
      camera.lookAt(0, cam[2], 0);
      renderer.setViewport(i * W, 0, W, H);
      renderer.setScissor(i * W, 0, W, H);
      renderer.render(scene, camera);
    });
    const labels = document.createElement('div');
    labels.style.cssText = 'position:absolute;top:14px;left:0;display:flex;font:30px sans-serif;color:#ccd';
    labels.innerHTML = flat ? '' : views.map(v => `<div style="width:${W}px;text-align:center">${v[1]}</div>`).join('');
    document.body.appendChild(labels);
  }, { m: model, views, W, H, cam, flat, selfLit });
  await tab.screenshot({ path: out });
  await browser.close();
  console.log('wrote ' + out);
})();
