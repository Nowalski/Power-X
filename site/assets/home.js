(() => {
  'use strict';

  const menu = document.getElementById('sections');
  const toggle = document.getElementById('sectionToggle');
  const compact = matchMedia('(max-width:880px)');
  function expand(open) {
    toggle.setAttribute('aria-expanded', String(open));
    menu.classList.toggle('expanded', open);
  }
  toggle.hidden = false;
  toggle.addEventListener('click', () => {
    const open = !menu.classList.contains('expanded');
    expand(open);
    if (open) menu.querySelector('a').focus({ preventScroll: true });
  });
  document.addEventListener('keydown', event => {
    if (event.key === 'Escape' && menu.classList.contains('expanded')) {
      expand(false);
      toggle.focus();
    }
  });
  document.addEventListener('click', event => {
    if (!toggle.contains(event.target)) expand(false);
  });
  document.addEventListener('focusin', event => {
    if (!menu.contains(event.target) && event.target !== toggle) expand(false);
  });
  compact.addEventListener('change', () => expand(false));

  const calm = matchMedia('(prefers-reduced-motion:reduce)');
  if (!window.IntersectionObserver) return;

  // Fire once as a section enters. Nothing starts hidden, including hash links.
  const entrances = new IntersectionObserver(entries => {
    for (const entry of entries) {
      if (!entry.isIntersecting) continue;
      if (!calm.matches) entry.target.classList.add('enter');
      entrances.unobserve(entry.target);
    }
  }, { rootMargin: '0px 0px -3% 0px' });
  document.querySelectorAll('.facts li,.tour,.note,.safety-intro,.vows li,.cli>div,.dl,.setup>div,.steps li,.band>.wrap>.kicker').forEach(el => {
    const group = el.parentElement;
    if (group.matches('.facts,.notes,.vows,.cli,.steps')) {
      el.style.setProperty('--delay', (Array.from(group.children).indexOf(el) % 4) * 65 + 'ms');
    }
    entrances.observe(el);
  });

  const links = Array.from(menu.querySelectorAll('a'));
  const current = new Set();
  const active = new IntersectionObserver(entries => {
    for (const entry of entries) {
      if (entry.isIntersecting) current.add(entry.target.id);
      else current.delete(entry.target.id);
    }
    const first = links.find(el => current.has(el.hash.slice(1)));
    for (const link of links) {
      if (first === link) link.setAttribute('aria-current', 'location');
      else link.removeAttribute('aria-current');
    }
  }, { rootMargin: '-30% 0px -60% 0px' });
  links.forEach(link => active.observe(document.querySelector(link.hash)));

  // Leave the still artwork in place on file://, without Wasm, or on load failure.
  if (!window.WebAssembly || !window.ResizeObserver || location.protocol === 'file:') return;
  async function load() {
    if (calm.matches) return;
    const response = await fetch('assets/crystal.wasm');
    if (!response.ok) return;
    const { instance } = await WebAssembly.instantiate(await response.arrayBuffer());
    instance.exports.__wasm_call_ctors?.();
    animate(instance.exports);
  }
  function initialize() { load().catch(() => {}); }
  if (calm.matches) calm.addEventListener('change', initialize, { once: true });
  else initialize();

  function animate(crystal) {
    const scene = document.querySelector('.scene');
    const canvas = scene.querySelector('canvas');
    const control = document.querySelector('.motion');
    const ctx = canvas.getContext('2d');
    if (!ctx) return;

    // Trace the silhouette in original image coordinates. Occlude the back
    // half of each orbit, and let the front half pass over the crystal.
    const glass = new Path2D('M430 198L634 168L713 200L826 337L960 127L1178 92L1237 143L1011 498L1267 836L1212 860L960 852L831 677L700 831L624 846L424 841L648 495Z');
    const outside = new Path2D(glass);
    outside.rect(0, 0, 1536, 1024);
    const glints = [[430,198],[1178,92],[625,845],[959,128],[1212,859],[790,407],[912,484],[504,813]];

    // Reuse a pre-rendered radial sprite instead of blurring hundreds of paths.
    const sprite = document.createElement('canvas');
    sprite.width = sprite.height = 128;
    const brush = sprite.getContext('2d');
    const radial = brush.createRadialGradient(64,64,0,64,64,64);
    radial.addColorStop(0,'#e9ffff');
    radial.addColorStop(.06,'#78dfff');
    radial.addColorStop(.19,'#178aff9c');
    radial.addColorStop(.46,'#0759ff36');
    radial.addColorStop(1,'#0028ff00');
    brush.fillStyle = radial;
    brush.fillRect(0,0,128,128);
    function glow(x,y,w,h,alpha) {
      ctx.globalAlpha = alpha;
      ctx.drawImage(sprite, x-w, y-h, 2*w, 2*h);
    }

    let time = 0, previous = 0, frame = 0, visible = false, paused = false;
    let targetX = 840, targetY = 500, x = targetX, y = targetY;
    let engaged = false, power = 0, hit = -5, hitX = 0, hitY = 0;
    const motes = Array.from({length: 155}, (_,i) => ({
      seed: (i * .61803399) % 1, x: (i * 271.53) % 1536
    }));

    function orbit(index) {
      const scale = 534 + index * 37;
      const angle = crystal.orbit(time,index,0);
      const px = a => 840 + scale * Math.cos(a);
      const py = a => crystal.height(a,time,y-500,index);
      let u = px(angle), v = py(angle);
      const near = Math.sin(angle) > 0;
      // Paint from the head back along the orbit. Split exactly where
      // the light passes behind the glass to keep the tail continuous.
      ctx.save();
      let clipped = !near;
      if (clipped) ctx.clip(outside,'evenodd');
      const light = .6 + .4 * power;
      glow(u,v,68,36,light);
      glow(u,v,12,6,1);
      for (let step = 1; step <= 62; step++) {
        const f = step / 62;
        const a = crystal.orbit(time,index,f);
        if (clipped !== (Math.sin(a) <= 0)) {
          ctx.restore();
          ctx.save();
          clipped = !clipped;
          if (clipped) ctx.clip(outside,'evenodd');
        }
        const nextX = px(a), nextY = py(a);
        ctx.beginPath();
        ctx.moveTo(u,v);
        ctx.lineTo(nextX,nextY);
        ctx.globalAlpha = (1-f) ** 2 * light;
        ctx.lineWidth = 1 + (1-f)*1.2;
        ctx.strokeStyle = step < 8 ? '#b8faff' : '#278aff';
        ctx.stroke();
        ctx.lineWidth = 7;
        ctx.globalAlpha *= .13;
        ctx.stroke();
        u = nextX;
        v = nextY;
      }
      ctx.restore();
    }

    function draw() {
      ctx.clearRect(0,0,1536,1024);
      ctx.lineCap = 'butt';
      ctx.globalCompositeOperation = 'lighter';
      ctx.save();
      ctx.clip(outside,'evenodd');
      for (let i = 0; i < 9; i++) {
        const head = ((time * (450+i*24) + i * 743) % 2150);
        ctx.beginPath();
        for (let u = 0; u <= 1536; u += 16) ctx.lineTo(u,crystal.beam(u,time,i));
        const trace = ctx.createLinearGradient(head-610,0,head+20,0);
        trace.addColorStop(0,'#006bff00');
        trace.addColorStop(.94,'#147eff');
        trace.addColorStop(1,'#4fcfff00');
        ctx.strokeStyle = trace;
        ctx.lineWidth = i % 3 === 0 ? 2.6 : 1.3;
        ctx.globalAlpha = .75;
        ctx.stroke();
        glow(head,crystal.beam(head,time,i),100,12,.9);
      }
      ctx.restore();
      for (const mote of motes) {
        const s = mote.seed, progress = crystal.dust(time,s);
        let u = mote.x + 35*Math.sin(time*.42+s*60) + (x-840)*.034*s;
        let v = 950 - progress*900 + (y-500)*.05*s;
        const age = time-hit;
        if (age < 1.6) {
          const d = Math.max(1,Math.hypot(u-hitX,v-hitY));
          const push = crystal.impulse(age,d) / d;
          u += (u-hitX)*push;
          v += (v-hitY)*push;
        }
        const alpha = Math.sin(progress*Math.PI) * (.19+.8*crystal.flare(time,s));
        glow(u,v,5+s*7,5+s*7,alpha);
        ctx.globalAlpha = alpha;
        ctx.fillStyle = '#82cdff';
        ctx.fillRect(u-1,v-1,1.4+s,1.4+s);
      }
      for (let i = 0; i < 3; i++) orbit(i);
      for (let i = 0; i < glints.length; i++) {
        const [u,v] = glints[i];
        const flash = crystal.flare(time,(i+1)/9);
        glow(u,v,107,107,flash*.65);
        glow(u,v,158,5,flash*.8);
        glow(u,v,5,65,flash*.7);
      }

      ctx.save();
      ctx.clip(glass);
      const sweep = (time * 340 % 2350) - 200;
      const sheen = ctx.createLinearGradient(sweep-135,0,sweep+230,135);
      sheen.addColorStop(0,'#0b80ff00');
      sheen.addColorStop(.46,'#71d4ff45');
      sheen.addColorStop(.5,'#ebffff52');
      sheen.addColorStop(1,'#0099ff00');
      ctx.fillStyle = sheen;
      ctx.globalAlpha = .75;
      ctx.fillRect(400,80,920,820);
      glow(x,y,360,360,.62*power);
      ctx.restore();
      if (time-hit < 1.6) {
        const size = 1 + 1000*(time-hit);
        const intensity = crystal.impulse(time-hit,size*.65)/105;
        glow(hitX,hitY,size,size,intensity);
        ctx.strokeStyle = '#58acff';
        ctx.globalAlpha = intensity*.5;
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.arc(hitX,hitY,size,0,Math.PI*2);
        ctx.stroke();
      }
    }

    function tick(now) {
      frame = requestAnimationFrame(tick);
      const elapsed = Math.min(50,now-previous);
      if (elapsed < 1000/60 - 1) return;
      previous = now;
      const follow = 1-Math.exp(-elapsed*.008);
      x += (targetX-x)*follow;
      y += (targetY-y)*follow;
      power += (Number(engaged)-power)*follow;
      time += elapsed*.001*(1+power*.55);
      draw();
    }
    function sync() {
      cancelAnimationFrame(frame);
      control.hidden = canvas.hidden = calm.matches;
      if (visible && !paused && !calm.matches && !document.hidden) {
        previous = performance.now();
        frame = requestAnimationFrame(tick);
      }
    }
    function point(event) {
      const rect = scene.getBoundingClientRect();
      targetX = (event.clientX-rect.left)*1536/rect.width;
      targetY = (event.clientY-rect.top)*1024/rect.height;
      engaged = true;
    }
    scene.addEventListener('pointermove',point);
    scene.addEventListener('pointerleave',() => { engaged = false; targetX = 840; targetY = 500; });
    scene.addEventListener('pointerdown',event => {
      if (paused || calm.matches) return;
      point(event);
      hit = time;
      hitX = targetX;
      hitY = targetY;
    });
    control.addEventListener('click',() => {
      paused = !paused;
      control.classList.toggle('paused',paused);
      control.title = paused ? 'Play animation' : 'Pause animation';
      control.setAttribute('aria-label',control.title);
      sync();
    });
    new ResizeObserver(() => {
      canvas.width = Math.min(1920, Math.round(scene.clientWidth * Math.min(devicePixelRatio,2)));
      canvas.height = Math.round(canvas.width * 2/3);
      ctx.setTransform(canvas.width/1536,0,0,canvas.height/1024,0,0);
      if (!calm.matches && visible) draw();
    }).observe(scene);
    new IntersectionObserver(([entry]) => {
      visible = entry.isIntersecting;
      sync();
    }).observe(scene);
    document.addEventListener('visibilitychange',sync);
    calm.addEventListener('change',sync);
  }
})();
