window.__templates = (() => {
  const D = Math.PI / 180;
  const add = (a, b, k = 1) => [a[0] + b[0] * k, a[1] + b[1] * k, a[2] + b[2] * k];
  const norm = v => { const n = Math.hypot(...v) || 1; return v.map(x => x / n); };
  const UP = [0, 1, 0], FWD = [0, 0, -1];
  function body(o) {
    const t = Object.assign({ trunk: 0, twist: 0, abd: 8, armFwd: 0, elbow: 10, hipR: 0, kneeR: 0, hipL: 0, kneeL: 0, footOut: 0, footDown: 0, guessed: [] }, o);
    const leg = (phi, kappa) => {
      const th = [0, -Math.cos(phi * D), -Math.sin(phi * D)], sh = [0, -Math.cos((phi - kappa) * D), -Math.sin((phi - kappa) * D)];
      return { th, sh, drop: -(0.43 * th[1] + 0.42 * sh[1]) };
    };
    const lr = leg(t.hipR, t.kneeR), ll = leg(t.hipL, t.kneeL);
    const yb = -0.84 + Math.max(lr.drop, ll.drop);   // ankles 8 cm above a floor at y = -0.92
    const P = new Array(25);
    P[0] = [0, yb, 2];
    const td = [0, Math.cos(t.trunk * D), -Math.sin(t.trunk * D)];
    P[1] = add(P[0], td, 0.28); P[20] = add(P[0], td, 0.53); P[2] = add(P[20], td, 0.08); P[3] = add(P[2], td, 0.15);
    const r = [Math.cos(t.twist * D), 0, Math.sin(t.twist * D)];
    P[8] = add(P[20], r, 0.19); P[4] = add(P[20], r, -0.19);
    for (const [s, sh, el, wr, ha, tip, th] of [[1, 8, 9, 10, 11, 23, 24], [-1, 4, 5, 6, 7, 21, 22]]) {
      const side = r.map(x => x * s);
      const a = norm(add(add(UP.map(x => -x * Math.cos(t.abd * D) * Math.cos(t.armFwd * D)), side, Math.sin(t.abd * D)), FWD, Math.sin(t.armFwd * D) * Math.cos(t.abd * D)));
      P[el] = add(P[sh], a, 0.30);
      const f = norm(add(a.map(x => x * Math.cos(t.elbow * D)), FWD, Math.sin(t.elbow * D)));
      P[wr] = add(P[el], f, 0.26); P[ha] = add(P[wr], f, 0.08); P[tip] = add(P[ha], f, 0.06); P[th] = add(add(P[ha], FWD, 0.03), side, -0.03);
    }
    for (const [s, hp, kn, an, ft, L] of [[1, 16, 17, 18, 19, lr], [-1, 12, 13, 14, 15, ll]]) {
      P[hp] = add(P[0], [0.09 * s, -0.02, 0]); P[kn] = add(P[hp], L.th, 0.43); P[an] = add(P[kn], L.sh, 0.42);
      const out = t.footOut * D * s;
      P[ft] = add(P[an], [0.13 * Math.sin(out), -0.05 - t.footDown, -0.13 * Math.cos(out)]);
    }
    const c = Math.cos((t.yaw || 0) * D), s = Math.sin((t.yaw || 0) * D), base = P[0].slice(), jit = () => (Math.random() * 2 - 1) * (t.noise || 0);
    for (let j = 0; j < 25; j++) {
      const dx = P[j][0] - base[0], dz = P[j][2] - base[2];
      P[j] = [base[0] + c * dx + s * dz + jit(), P[j][1] + jit(), base[2] - s * dx + c * dz + jit()];
    }
    const Q = P.map(() => 'ok');
    for (const j of t.guessed) Q[j] = 'inferred';
    return { P, Q, floor: [0, 1, 0, 0.92] };
  }
  window.__templateBody = body;
  return {
    standing: body({}),
    't-pose': body({ abd: 90, elbow: 0 }),
    'half squat': body({ hipR: 50, kneeR: 90, hipL: 50, kneeL: 90, trunk: 25, armFwd: 60, abd: 5 }),
    'deep squat': body({ hipR: 100, kneeR: 130, hipL: 100, kneeL: 130, trunk: 40, armFwd: 80, abd: 5 }),
    'trunk bent 45': body({ trunk: 45, armFwd: 45, abd: 5, elbow: 5 }),
    'one knee behind (lunge)': body({ hipR: 40, kneeR: 60, hipL: -25, kneeL: 40, trunk: 5 }),
    seated: body({ hipR: 90, kneeR: 90, hipL: 90, kneeL: 90, trunk: 5, armFwd: 30, elbow: 60 }),
    'box at the floor': body({ hipR: 80, kneeR: 110, hipL: 80, kneeL: 110, trunk: 50, armFwd: 50, abd: 8, elbow: 5 }),
    'trunk twist 30': body({ twist: 30 }),
    'feet turned out 25': body({ footOut: 25 }),
    'Kinect-like noise': body({ twist: 55, footOut: 70, footDown: 0.08, guessed: [4, 8] }),
  };
})();

window.__showTemplate = async (name) => {
  const tpl = window.__templates[name];
  window.__fake = { t: 0, status: 'Template subject: ' + name, phones: [{ name: 'template', fps: 30, aligned: true, fit_cm: 0, seen: true }],
    bodies: { kinect: tpl, cameras: { P: tpl.P, Q: tpl.Q }, combined: { P: tpl.P, Q: tpl.Q, src: tpl.P.map(() => 'template') } } };
  if (!window.__realFetch) window.__realFetch = window.fetch;
  window.fetch = (url, opt) => String(url).includes(':8452/') ? Promise.resolve(new Response(JSON.stringify(window.__fake))) : window.__realFetch(url, opt);
  await new Promise(r => setTimeout(r, 2000));
  const W = window.liveViews4, A = window.liveAvatar, T = A.THREE, wp = o => o.getWorldPosition(new T.Vector3());
  const P = tpl.P.map(p => new T.Vector3(...p));
  const views = W.views4.filter(v => v.rig);
  const spine = P[0].clone();
  const place = [[0, 0.25, -3.2], [3.2, 0.25, 0], [2.3, 0.6, -2.3]];
  views.forEach((v, i) => { v.controls.target.copy(spine); v.camera.position.copy(spine.clone().add(new T.Vector3(...place[i]))); v.controls.update(); });
  const out = {};
  for (const v of views) {
    const B = v.rig.bones, worst = [];
    for (const [bn, cn, from, to, , kind] of A.CHAIN) {
      if (kind === 'head') continue;
      const have = wp(B[cn]).sub(wp(B[bn])).normalize(), want = P[to].clone().sub(P[from]).normalize();
      worst.push([bn, Math.round(have.angleTo(want) * 180 / Math.PI)]);
    }
    worst.sort((a, b) => b[1] - a[1]);
    const up = P[20].clone().sub(P[0]).normalize(), flat = x => x.clone().projectOnPlane(up).normalize();
    const tw = (a, b) => Math.round(Math.atan2(new T.Vector3().crossVectors(a, b).dot(up), a.dot(b)) * 180 / Math.PI);
    const chestRight = new T.Vector3(1, 0, 0).applyQuaternion(B.Spine2.getWorldQuaternion(new T.Quaternion()).multiply(v.rig.rest.Spine2.q.clone().invert()).multiply(v.rig.rest.Spine2.chestFrame));
    const pelvisRight = flat(wp(B.RightUpLeg).sub(wp(B.LeftUpLeg)));
    // Knee bend side
    const side = (h, k, a) => { const l = a.clone().sub(h); const off = k.clone().sub(h).projectOnVector(l).add(h); return Math.sign(k.clone().sub(off).dot(new T.Vector3(0, 0, -1))); };
    const knees = [[16, 17, 18, 'RightUpLeg', 'RightLeg', 'RightFoot'], [12, 13, 14, 'LeftUpLeg', 'LeftLeg', 'LeftFoot']].map(([h, k, a, bh, bk, ba]) =>
      side(P[h], P[k], P[a]) === side(wp(B[bh]), wp(B[bk]), wp(B[ba])) || P[k].distanceTo(P[h].clone().lerp(P[a], 0.5)) < 0.02 ? 'ok' : 'WRONG');
    const fwd = new T.Vector3(0, 0, -1), upW = new T.Vector3(0, 1, 0);
    const footHeading = (a, f) => { const d = wp(B[f]).sub(wp(B[a])); const h = d.clone().projectOnPlane(upW).normalize();
      return [Math.round(Math.atan2(new T.Vector3().crossVectors(fwd, h).dot(upW), fwd.dot(h)) * 180 / Math.PI), Math.round(Math.asin(-d.normalize().y) * 180 / Math.PI)]; };
    const fr = footHeading('RightFoot', 'RightToeBase'), fl = footHeading('LeftFoot', 'LeftToeBase');
    const s = v.rig.avatar.scale;
    out[v.key] = { worstBones: worst.slice(0, 3).map(w => w.join(' ') + '°').join(', '), pelvisGapCm: Math.round(wp(v.rig.hips).distanceTo(P[0]) * 100),
      chestVsShouldersDeg: tw(flat(chestRight), flat(P[8].clone().sub(P[4]))), chestVsPelvisDeg: tw(pelvisRight, flat(chestRight)),
      measuredShouldersVsHipsDeg: tw(flat(P[16].clone().sub(P[12])), flat(P[8].clone().sub(P[4]))), kneeBend: knees.join('/'),
      feetHeadingDeg: `R ${fr[0]} L ${fl[0]}`, feetSlopeDeg: `R ${fr[1]} L ${fl[1]} (rest R ${Math.round(v.rig.rest.RightFoot.slope * 180 / Math.PI)})`,
      evenScale: Math.abs(s.x - s.y) < 1e-6 && Math.abs(s.y - s.z) < 1e-6 ? s.x.toFixed(3) : 'UNEVEN' };
  }
  return out;
};
window.__avatarCheck = (v, body) => {
  const A = window.liveAvatar, T = A.THREE, rig = v.rig, B = rig.bones, R = rig.rest;
  const wp = o => o.getWorldPosition(new T.Vector3()), wq = o => o.getWorldQuaternion(new T.Quaternion());
  const P = body.P.map(p => new T.Vector3(...p)), deg = a => Math.round(a * 180 / Math.PI);
  const n = new T.Vector3(...(body.floor || [0, 1, 0])).normalize();
  const hipRight = P[16].clone().sub(P[12]), bodyFwd = new T.Vector3().crossVectors(n, hipRight).normalize();
  const restFwd = new T.Vector3(0, 0, 1).applyQuaternion(rig.restHipsFrame).negate();
  const turned = (bone, vec) => vec.clone().applyQuaternion(wq(B[bone]).multiply(R[bone].q.clone().invert()));
  const perp = (x, axis) => x.clone().projectOnPlane(axis).normalize();
  const out = { knees: [], soles: [], armRoll: [] };
  for (const [up, low, foot, h, k, a] of [['RightUpLeg', 'RightLeg', 'RightFoot', 16, 17, 18], ['LeftUpLeg', 'LeftLeg', 'LeftFoot', 12, 13, 14]]) {
    const thigh = wp(B[low]).sub(wp(B[up])).normalize();
    const cap = perp(turned(up, restFwd), thigh);
    const line = P[a].clone().sub(P[h]), off = P[k].clone().sub(P[h]).sub(P[k].clone().sub(P[h]).projectOnVector(line));
    const bent = P[k].clone().sub(P[h]).angleTo(P[a].clone().sub(P[k])) > 15 * Math.PI / 180;
    out.knees.push(deg(cap.angleTo(perp(bent ? off : bodyFwd, thigh))));
    out.soles.push(deg(turned(foot, new T.Vector3(0, 1, 0)).angleTo(n)));
  }
  for (const [up, low, sh, el, wr, sb] of [['RightArm', 'RightForeArm', 8, 9, 10, 'RightShoulder'], ['LeftArm', 'LeftForeArm', 4, 5, 6, 'LeftShoulder']]) {
    const upper = wp(B[low]).sub(wp(B[up])).normalize();
    const bent = P[el].clone().sub(P[sh]).angleTo(P[wr].clone().sub(P[el])) > 15 * Math.PI / 180;
    if (bent) {
      const have = new T.Vector3().crossVectors(upper, wp(B[up.replace('Arm', 'Hand')]).sub(wp(B[low])));
      const want = new T.Vector3().crossVectors(P[el].clone().sub(P[sh]), P[wr].clone().sub(P[el]));
      out.armRoll.push('bend ' + deg(have.angleTo(want)));
    } else {
      const shoulder = B[up].parent, parentRest = R.Spine2.q.clone().multiply(shoulder.quaternion);
      const ref = wq(shoulder).multiply(parentRest.invert()).multiply(R[up].q.clone());
      const refDir = R[up].dir.clone().applyQuaternion(ref.clone().multiply(R[up].q.clone().invert()));
      const swing = new T.Quaternion().setFromUnitVectors(refDir, upper).multiply(ref);
      const rel = wq(B[up]).multiply(swing.invert());
      out.armRoll.push('roll ' + deg(2 * Math.acos(Math.min(1, Math.abs(rel.w)))));
    }
  }
  const up = P[20].clone().sub(P[1]).normalize(), flat = x => x.clone().projectOnPlane(up).normalize();
  const tw = (a, b) => deg(Math.atan2(new T.Vector3().crossVectors(a, b).dot(up), a.dot(b)));
  const chestRight = new T.Vector3(1, 0, 0).applyQuaternion(wq(B.Spine2).multiply(R.Spine2.q.clone().invert()).multiply(R.Spine2.chestFrame));
  const pelvisRight = flat(wp(B.RightUpLeg).sub(wp(B.LeftUpLeg)));
  out.chest = { vsShoulders: tw(flat(P[8].clone().sub(P[4])), flat(chestRight)), pelvisVsHips: tw(flat(hipRight), pelvisRight) };
  let worst = 0, worstName = '';
  for (const [bn, cn, from, to, , kind] of A.CHAIN) {
    if (kind === 'head' || bn.endsWith('Foot')) continue;
    const e = deg(wp(B[cn]).sub(wp(B[bn])).angleTo(P[to].clone().sub(P[from])));
    if (e > worst) { worst = e; worstName = bn; }
  }
  out.bones = worstName + ' ' + worst;
  return out;
};

window.__templateAt = t => {
  const S = p => Math.sin(2 * Math.PI * t / p), C = p => 0.5 - 0.5 * Math.cos(2 * Math.PI * t / p);
  const sq = C(7);
  return window.__templateBody({ yaw: 50 * S(6), armFwd: 90 * C(4), abd: 10 + 60 * C(5), elbow: 10 + 70 * (0.5 + 0.5 * S(3)), twist: 25 * S(4.5),
    hipR: 60 * sq, kneeR: 100 * sq, hipL: 60 * sq, kneeL: 100 * sq, trunk: 20 * sq, noise: 0.015 });
};

window.__motionTest = async (seconds = 30) => {
  const body = window.__templateBody, W = window.liveViews4;
  if (!window.__realFetch) window.__realFetch = window.fetch;
  window.fetch = (url, opt) => String(url).includes(':8452/') ? Promise.resolve(new Response(JSON.stringify(window.__fake))) : window.__realFetch(url, opt);
  const feed = b => { window.__fake = { t: 0, status: 'Template subject moving', phones: [], bodies: { kinect: b, cameras: { P: b.P, Q: b.Q }, combined: { P: b.P, Q: b.Q, src: b.P.map(() => 'template') } } }; return b; };
  const at = window.__templateAt;
  const views = W.views4.filter(v => v.rig), seen = {};
  const keep = (key, o) => { const m = seen[key] = seen[key] || { knees: [], soles: [], chestVsShoulders: [] };
    m.knees.push(...o.knees); m.soles.push(...o.soles); m.chestVsShoulders.push(Math.abs(o.chest.vsShoulders)); };
  const t0 = performance.now();
  let last = feed(at(0));
  while (performance.now() - t0 < seconds * 1000) {
    await new Promise(r => setTimeout(r, 120));
    const shown = last;
    last = feed(at((performance.now() - t0) / 1000));
    if (performance.now() - t0 > 2000) for (const v of views) keep(v.key, window.__avatarCheck(v, shown));   // after settling in
  }
  const spread = a => { const s = a.slice().sort((x, y) => x - y); return `median ${s[Math.floor(s.length / 2)]}, 95% ${s[Math.floor(s.length * 0.95)]}, max ${s[s.length - 1]}`; };
  const maxes = {};
  for (const k in seen) maxes[k] = { knees: spread(seen[k].knees), soles: spread(seen[k].soles), chestVsShoulders: spread(seen[k].chestVsShoulders) };
  const still = feed(body({}));
  await new Promise(r => setTimeout(r, 2500));
  const after = {};
  for (const v of views) after[v.key] = window.__avatarCheck(v, still);
  return { whileMoving: maxes, standingStillAfter: after };
};
window.__liveCheck = async (seconds = 30) => {
  const W = window.liveViews4, views = W.views4.filter(v => v.rig), seen = {};
  const spread = a => { if (!a.length) return 'no samples'; const s = a.slice().sort((x, y) => x - y);
    return `median ${s[Math.floor(s.length / 2)]}, 95% ${s[Math.floor(s.length * 0.95)]}, max ${s[s.length - 1]}`; };
  const t0 = performance.now();
  while (performance.now() - t0 < seconds * 1000) {
    await new Promise(r => setTimeout(r, 150));
    const d = W.bodies4.state === 'ok' && W.bodies4.data, all = d && d.bodies;
    if (!all) continue;
    for (const v of views) {
      const b = all[v.key];
      if (!b || !Array.isArray(b.P) || !v.rig.avatar.visible) continue;
      const body = { P: b.P, Q: b.Q, floor: b.floor || (all.kinect && all.kinect.floor) || W.bodies4.floor };
      const o = window.__avatarCheck(v, body), m = seen[v.key] = seen[v.key] || { samples: 0, knees: [], soles: [], chestVsShoulders: [], pelvisVsHips: [], bones: [], armRoll: [] };
      m.samples++;
      m.knees.push(...o.knees); m.soles.push(...o.soles); m.pelvisVsHips.push(Math.abs(o.chest.pelvisVsHips));
      if (b.Q[4] === 'ok' && b.Q[8] === 'ok') m.chestVsShoulders.push(Math.abs(o.chest.vsShoulders));
      m.bones.push(+o.bones.split(' ').pop());
      for (const a of o.armRoll) m.armRoll.push(+a.split(' ').pop());
    }
  }
  const out = {};
  for (const k in seen) { out[k] = { samples: seen[k].samples }; for (const f of ['knees', 'soles', 'chestVsShoulders', 'pelvisVsHips', 'bones', 'armRoll']) out[k][f] = spread(seen[k][f]); }
  return out;
};
window.__replayCheck = async (url, speed = 0.5) => {
  const rows = (await (window.__realFetch || fetch)(url).then(r => r.text())).trim().split('\n').map(l => JSON.parse(l));
  const W = window.liveViews4, A = window.liveAvatar, T = A.THREE, views = W.views4.filter(v => v.rig);
  const wp = o => o.getWorldPosition(new T.Vector3()), deg = a => Math.round(a * 180 / Math.PI);
  if (!window.__realFetch) window.__realFetch = window.fetch;
  let current = rows[0];
  window.fetch = (u, opt) => String(u).includes(':8452/') ? Promise.resolve(new Response(JSON.stringify(current))) : window.__realFetch(u, opt);
  const seen = {}, put = (k, f, x) => { const m = seen[k] = seen[k] || {}; (m[f] = m[f] || []).push(x); };
  const t0 = performance.now(), r0 = rows[0].read;
  for (let i = 0; i < rows.length; i++) {
    current = rows[i];
    const due = t0 + (rows[i].read - r0) * 1000 / speed;
    while (performance.now() < due) await new Promise(r => setTimeout(r, 5));
    const next = i + 1 < rows.length ? t0 + (rows[i + 1].read - r0) * 1000 / speed : due + 200;
    while (!(W.bodies4.data && W.bodies4.data.t === current.t) && performance.now() < next - 60) await new Promise(r => setTimeout(r, 5));
    if (!(W.bodies4.data && W.bodies4.data.t === current.t)) continue;
    await new Promise(r => setTimeout(r, 60));
    for (const v of views) {
      const b = current.bodies[v.key];
      if (!b || !v.rig.avatar.visible) continue;
      const body = { P: b.P, Q: b.Q, floor: b.floor || (current.bodies.kinect && current.bodies.kinect.floor) || W.bodies4.floor };
      const o = window.__avatarCheck(v, body), P = b.P.map(p => new T.Vector3(...p)), B = v.rig.bones;
      for (const x of o.knees) put(v.key, 'knees', x);
      for (const x of o.soles) put(v.key, 'soles', x);
      put(v.key, 'pelvis vs hips', Math.abs(o.chest.pelvisVsHips));
      if (b.Q[4] === 'ok' && b.Q[8] === 'ok') put(v.key, 'chest vs shoulders', Math.abs(o.chest.vsShoulders));
      for (const [bn, cn, from, to, , kind] of A.CHAIN) {
        if (kind === 'head' || bn.endsWith('Foot')) continue;
        put(v.key, bn, deg(wp(B[cn]).sub(wp(B[bn])).angleTo(P[to].clone().sub(P[from]))));
      }
    }
  }
  window.fetch = window.__realFetch;
  const spread = a => { const s = a.slice().sort((x, y) => x - y); return `${s[Math.floor(s.length / 2)]} / ${s[Math.floor(s.length * 0.95)]} / ${s[s.length - 1]}`; };
  const out = { readings: rows.length };
  for (const k in seen) { out[k] = { samples: seen[k].soles ? seen[k].soles.length / 2 : 0 }; for (const f in seen[k]) out[k][f] = spread(seen[k][f]); }
  return out;
};
'templates ready: ' + Object.keys(window.__templates).join(', ');
