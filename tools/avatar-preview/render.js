// Renders preview.json (from `dotnet run`) with three.js in headless Chromium: preview.png.
// Needs Playwright with Chromium, and three: `npm i three@0.160.0` (or set THREE_PATH to three.min.js).
const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');

const threePath = process.env.THREE_PATH || path.join(path.dirname(require.resolve('three')), 'three.min.js');
const data = fs.readFileSync(process.argv[2] || 'preview.json', 'utf8');
const out = process.argv[3] || 'preview.png';

const views = process.env.VIEWS ? JSON.parse(process.env.VIEWS) : [
  ['standing', 200, 'Front'],
  ['standing', 290, 'Side'],
  ['standing', 20, 'Back'],
  ['hanging', 210, 'Hanging by one hand'],
  ['inventory', 195, 'Checking inventory'],
  ['inventory', 270, 'Inventory, side'],
];

const page = `<html><body style="margin:0;background:#16171a"><canvas id="c"></canvas></body></html>`;

(async () => {
  const browser = await chromium.launch({ args: ['--use-gl=swiftshader', '--enable-unsafe-swiftshader'] });
  const W = Number(process.env.VIEW_W || 360), H = Number(process.env.VIEW_H || 620);
  const tab = await browser.newPage({ viewport: { width: W * views.length, height: H }, deviceScaleFactor: 2 });
  await tab.setContent(page);
  await tab.addScriptTag({ path: threePath });
  const cam = (process.env.CAM || '4.3,1.35,1.02').split(',').map(Number);
  // FLAT=1: even, bright light on a plain grey backdrop (reference images for 3D tools).
  const flat = process.env.FLAT === '1';
  await tab.evaluate(({ data, views, W, H, cam, flat }) => {
    const model = JSON.parse(data);
    const renderer = new THREE.WebGLRenderer({ canvas: document.getElementById('c'), antialias: true });
    renderer.setPixelRatio(2);
    renderer.setSize(W * views.length, H);
    renderer.setScissorTest(true);
    const materials = model.textures.map((t, i) => {
      const bytes = Uint8Array.from(atob(t.data), c => c.charCodeAt(0));
      const tex = new THREE.DataTexture(bytes, t.w, t.h, THREE.RGBAFormat);
      tex.magFilter = THREE.NearestFilter; tex.minFilter = THREE.NearestFilter;
      tex.wrapS = tex.wrapT = THREE.RepeatWrapping; tex.colorSpace = THREE.SRGBColorSpace; tex.needsUpdate = true;
      if ((model.glass || []).includes(i)) return new THREE.MeshLambertMaterial({ map: tex, transparent: true, opacity: 0.28, depthWrite: false, side: THREE.DoubleSide });
      return new THREE.MeshLambertMaterial({ map: tex, emissive: [9].concat(model.emissive || [], model.emissive2 || []).includes(i) ? 0xfff0c0 : 0x000000, side: THREE.DoubleSide });
    });
    const scenes = {};
    for (const name of Object.keys(model.figures)) {
      const scene = new THREE.Scene();
      scene.background = new THREE.Color(flat ? 0x8a8a8a : 0x16171a);
      scene.add(new THREE.HemisphereLight(0xc8ccd6, 0x2a2420, 1.6));
      if (flat) scene.add(new THREE.AmbientLight(0xffffff, 2.2));
      const key = new THREE.DirectionalLight(0xffffff, 1.4); key.position.set(-2, 3, 3); scene.add(key);
      const rim = new THREE.DirectionalLight(0x99aaff, 0.6); rim.position.set(2, 2, -3); scene.add(rim);
      const bySlot = {};
      for (const t of model.figures[name]) {
        const g = (bySlot[t[0]] = bySlot[t[0]] || { p: [], n: [], uv: [] });
        for (let v = 0; v < 3; v++) {
          const o = 1 + v * 8;
          g.p.push(t[o], t[o + 1], -t[o + 2]);
          g.n.push(t[o + 3], t[o + 4], -t[o + 5]);
          g.uv.push(t[o + 6], t[o + 7]);
        }
      }
      for (const slot of Object.keys(bySlot)) {
        const g = new THREE.BufferGeometry();
        g.setAttribute('position', new THREE.Float32BufferAttribute(bySlot[slot].p, 3));
        g.setAttribute('normal', new THREE.Float32BufferAttribute(bySlot[slot].n, 3));
        g.setAttribute('uv', new THREE.Float32BufferAttribute(bySlot[slot].uv, 2));
        scene.add(new THREE.Mesh(g, materials[slot]));
      }
      const floor = new THREE.Mesh(new THREE.CircleGeometry(0.6, 32), new THREE.MeshStandardMaterial({ color: 0x24262b }));
      floor.rotation.x = -Math.PI / 2;
      if (!flat && name !== 'hanging' && name !== 'skins' && !name.startsWith('grip:')) scene.add(floor);
      scenes[name] = scene;
    }
    views.forEach(([name, angle, label], i) => {
      const camera = new THREE.PerspectiveCamera(30, W / H, 0.1, 50);
      const a = angle * Math.PI / 180;
      if (name === 'skins') {
        const n = Math.min(3, model.skins.length);
        const d = 1.0 * n * 1.02 / (2 * Math.tan(15 * Math.PI / 180) * (W / H));
        camera.position.set(Math.sin(a) * d, 0.08, Math.cos(a) * d);
        camera.lookAt(0, 0.08, 0);
      } else {
        // CAM="distance,height,lookHeight" moves the camera, e.g. "1.3,1.7,1.62" for a head close-up.
        const [dist, camY, lookY] = cam;
        camera.position.set(Math.sin(a) * dist, camY, Math.cos(a) * dist);
        camera.lookAt(0, lookY, 0);
      }
      renderer.setViewport(i * W, 0, W, H);
      renderer.setScissor(i * W, 0, W, H);
      renderer.render(scenes[name], camera);
    });
    const labels = document.createElement('div');
    labels.style.cssText = 'position:absolute;top:14px;left:0;display:flex;font:15px sans-serif;color:#ccd';
    labels.innerHTML = flat ? '' : views.map(v => `<div style="width:${W}px;text-align:center">${v[2]}</div>`).join('');
    if (views.length === 1 && views[0][0] === 'skins') {
      // Put each skin's name under its hands by projecting its spot through the camera.
      const [, angle] = views[0];
      const a = angle * Math.PI / 180;
      const n = Math.min(3, model.skins.length), rows = Math.ceil(model.skins.length / n);
      const d = 1.0 * n * 1.02 / (2 * Math.tan(15 * Math.PI / 180) * (W / H));
      const camera = new THREE.PerspectiveCamera(30, W / H, 0.1, 50);
      camera.position.set(Math.sin(a) * d, 0.08, Math.cos(a) * d);
      camera.lookAt(0, 0.08, 0);
      camera.updateMatrixWorld();
      model.skins.forEach((name, i) => {
        const x = (i % n - (n - 1) * 0.5) * 1.0, y = ((rows - 1) * 0.5 - Math.floor(i / n)) * 0.42 - 0.17;
        const p = new THREE.Vector3(x, y, 0).project(camera);
        const el = document.createElement('div');
        el.style.cssText = `position:absolute;left:${(p.x + 1) / 2 * W - 150}px;top:${(1 - p.y) / 2 * H}px;width:300px;text-align:center;font:17px sans-serif;color:#dde`;
        el.textContent = name;
        document.body.appendChild(el);
      });
    }
    document.body.appendChild(labels);
  }, { data, views, W, H, cam, flat });
  await tab.screenshot({ path: out });
  await browser.close();
  console.log('wrote ' + out);
})();
