namespace VlcRedesign.Services;

/// <summary>The web remote's single page: transport, a seekable progress bar and volume, polling /status once a second.</summary>
public static class WebRemotePage
{
    public const string Html = """
<!doctype html>
<html lang="en">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="theme-color" content="#0b0b0b">
<title>VLC remote</title>
<style>
  :root { --accent: #d37918; --bg: #0b0b0b; --panel: #151515; --raised: #1e1e1e; --fg: #e6e6e6; --dim: #8a8a8a; }
  * { box-sizing: border-box; -webkit-tap-highlight-color: transparent; }
  html, body { margin: 0; height: 100%; background: var(--bg); color: var(--fg);
    font: 15px/1.4 "Inter", "Segoe UI", system-ui, -apple-system, sans-serif; }
  main { max-width: 460px; margin: 0 auto; min-height: 100%; padding: 28px 22px calc(28px + env(safe-area-inset-bottom));
    display: flex; flex-direction: column; gap: 30px; }
  .brand { display: flex; align-items: center; gap: 10px; color: var(--dim); font-size: 13px; letter-spacing: .08em; text-transform: uppercase; }
  .cone { width: 22px; height: 22px; border-radius: 6px; background: var(--accent); display: grid; place-items: center; }
  .cone svg { width: 14px; height: 14px; fill: #0b0b0b; }
  .live { margin-left: auto; display: flex; align-items: center; gap: 7px; text-transform: none; letter-spacing: 0; }
  .live i { width: 8px; height: 8px; border-radius: 50%; background: #555; }
  .live.on i { background: #3fbf6b; box-shadow: 0 0 0 4px #3fbf6b22; }
  h1 { margin: 0; font-size: 26px; line-height: 1.2; font-weight: 650; overflow: hidden; display: -webkit-box;
    -webkit-line-clamp: 2; -webkit-box-orient: vertical; word-break: break-word; }
  .state { margin-top: 8px; color: var(--accent); font-weight: 600; font-size: 13px; letter-spacing: .06em; text-transform: uppercase; }
  .track { position: relative; height: 14px; border-radius: 7px; background: var(--raised); cursor: pointer; touch-action: none; }
  .fill { position: absolute; inset: 0 auto 0 0; width: 0; border-radius: 7px; background: var(--accent); }
  .times { display: flex; justify-content: space-between; margin-top: 12px; font-variant-numeric: tabular-nums; color: var(--dim); }
  .times b { color: var(--fg); font-weight: 600; font-size: 17px; }
  .transport { display: grid; grid-template-columns: 1fr 1fr auto 1fr 1fr; align-items: center; gap: 8px; }
  button { font: inherit; color: var(--fg); background: none; border: 0; cursor: pointer; display: grid; place-items: center; }
  button svg { width: 26px; height: 26px; fill: currentColor; }
  .t { height: 56px; border-radius: 16px; }
  .t:active, .wide:active, .mute:active { background: var(--raised); }
  .skip { position: relative; }
  .skip span { position: absolute; bottom: 7px; font-size: 10px; font-weight: 700; color: var(--dim); }
  .play { width: 84px; height: 84px; border-radius: 50%; background: var(--accent); color: #0b0b0b; box-shadow: 0 10px 30px -8px var(--accent); }
  .play svg { width: 36px; height: 36px; }
  .volume { display: flex; align-items: center; gap: 16px; background: var(--panel); border-radius: 22px; padding: 14px 18px; }
  .mute { width: 44px; height: 44px; border-radius: 14px; flex: none; }
  .mute.off { color: var(--accent); }
  input[type=range] { flex: 1; -webkit-appearance: none; appearance: none; height: 44px; background: none; margin: 0; }
  input[type=range]::-webkit-slider-runnable-track { height: 8px; border-radius: 4px; background: linear-gradient(var(--accent), var(--accent)) 0 / var(--v, 50%) 100% no-repeat, var(--raised); }
  input[type=range]::-moz-range-track { height: 8px; border-radius: 4px; background: var(--raised); }
  input[type=range]::-moz-range-progress { height: 8px; border-radius: 4px; background: var(--accent); }
  input[type=range]::-webkit-slider-thumb { -webkit-appearance: none; width: 24px; height: 24px; margin-top: -8px; border-radius: 50%; background: var(--fg); border: 0; }
  input[type=range]::-moz-range-thumb { width: 24px; height: 24px; border-radius: 50%; background: var(--fg); border: 0; }
  .pct { min-width: 64px; text-align: right; font-size: 22px; font-weight: 650; font-variant-numeric: tabular-nums; }
  .pct small { font-size: 13px; color: var(--dim); font-weight: 500; }
  .actions { display: grid; grid-template-columns: 1fr 1fr; gap: 12px; margin-top: auto; }
  .wide { height: 58px; border-radius: 18px; background: var(--panel); display: flex; align-items: center; justify-content: center; gap: 10px; font-weight: 600; }
  .wide svg { width: 22px; height: 22px; }
  .wide.on { background: color-mix(in srgb, var(--accent) 22%, var(--panel)); color: var(--accent); }
  .error { color: #e0675a; text-align: center; min-height: 1.4em; font-size: 13px; }
</style>
</head>
<body>
<main>
  <div class="brand"><span class="cone"><svg viewBox="0 0 24 24"><path d="M12 2 4.5 20h15z"/></svg></span>VLC remote
    <span class="live" id="live"><i></i><span id="liveText">Connecting</span></span></div>
  <section>
    <h1 id="title">Nothing playing</h1>
    <div class="state" id="state">Stopped</div>
  </section>
  <section>
    <div class="track" id="track"><div class="fill" id="fill"></div></div>
    <div class="times"><b id="time">0:00</b><span id="length">0:00</span></div>
  </section>
  <section class="transport">
    <button class="t" data-cmd="previous" aria-label="Previous"><svg viewBox="0 0 24 24"><path d="M6 5h2v14H6zM20 5v14L9.5 12z"/></svg></button>
    <button class="t skip" data-cmd="seek" data-v="-10" aria-label="Back 10 seconds"><svg viewBox="0 0 24 24"><path d="M12 5V1L7 6l5 5V7a6 6 0 1 1-6 6H4a8 8 0 1 0 8-8z"/></svg><span>10</span></button>
    <button class="play" data-cmd="play" aria-label="Play or pause"><svg viewBox="0 0 24 24" id="playIcon"><path d="M8 5v14l11-7z"/></svg></button>
    <button class="t skip" data-cmd="seek" data-v="10" aria-label="Forward 10 seconds"><svg viewBox="0 0 24 24"><path d="M12 5V1l5 5-5 5V7a6 6 0 1 0 6 6h2a8 8 0 1 1-8-8z"/></svg><span>10</span></button>
    <button class="t" data-cmd="next" aria-label="Next"><svg viewBox="0 0 24 24"><path d="M16 5h2v14h-2zM4 5v14l10.5-7z"/></svg></button>
  </section>
  <section class="volume">
    <button class="mute" id="mute" data-cmd="mute" aria-label="Mute"><svg viewBox="0 0 24 24" id="muteIcon"></svg></button>
    <input type="range" id="vol" min="0" max="200" step="5" value="100" aria-label="Volume">
    <div class="pct"><span id="pct">100</span><small>%</small></div>
  </section>
  <div class="error" id="error"></div>
  <section class="actions">
    <button class="wide" data-cmd="stop"><svg viewBox="0 0 24 24"><rect x="6" y="6" width="12" height="12" rx="2"/></svg>Stop</button>
    <button class="wide" id="fs" data-cmd="fullscreen"><svg viewBox="0 0 24 24"><path d="M4 4h6v2H6v4H4zm10 0h6v6h-2V6h-4zM4 14h2v4h4v2H4zm14 0h2v6h-6v-2h4z"/></svg>Fullscreen</button>
  </section>
</main>
<script>
const $ = id => document.getElementById(id);
const PLAY = '<path d="M8 5v14l11-7z"/>', PAUSE = '<path d="M6 5h4v14H6zm8 0h4v14h-4z"/>';
const SOUND = '<path d="M4 9h4l5-4v14l-5-4H4zm12.5 3a4.5 4.5 0 0 0-2.5-4v8a4.5 4.5 0 0 0 2.5-4z"/>';
const MUTED = '<path d="M4 9h4l5-4v14l-5-4H4zm12.6-.4 1.4-1.4 2.1 2.1 2.1-2.1 1.4 1.4-2.1 2.1 2.1 2.1-1.4 1.4-2.1-2.1-2.1 2.1-1.4-1.4 2.1-2.1z"/>';
let status = null, dragging = false, volumeBusy = 0;
const clock = ms => { const s = Math.max(0, Math.floor(ms / 1000)), h = Math.floor(s / 3600), m = Math.floor(s / 60) % 60, x = String(s % 60).padStart(2, '0');
  return h ? `${h}:${String(m).padStart(2, '0')}:${x}` : `${m}:${x}`; };
function show(s) {
  status = s;
  document.documentElement.style.setProperty('--accent', s.accent);
  $('title').textContent = s.title || 'Nothing playing';
  $('state').textContent = { playing: 'Playing', paused: 'Paused', opening: 'Opening' }[s.state] || 'Stopped';
  $('playIcon').innerHTML = s.state === 'playing' ? PAUSE : PLAY;
  $('time').textContent = clock(s.time);
  $('length').textContent = clock(s.length);
  if (!dragging) $('fill').style.width = (s.length > 0 ? Math.min(100, 100 * s.time / s.length) : 0) + '%';
  $('vol').max = s.maxVolume;
  if (Date.now() > volumeBusy) { $('vol').value = s.volume; paintVolume(); }
  $('muteIcon').innerHTML = s.muted ? MUTED : SOUND;
  $('mute').classList.toggle('off', s.muted);
  $('fs').classList.toggle('on', s.fullscreen);
  $('live').classList.add('on'); $('liveText').textContent = 'Connected'; $('error').textContent = '';
}
function lost(e) { $('live').classList.remove('on'); $('liveText').textContent = 'Offline'; $('error').textContent = e; }
async function call(path, options) {
  try {
    const r = await fetch(path, options);
    if (!r.ok) throw new Error(r.status === 401 ? 'Wrong password' : 'The player answered ' + r.status);
    show(await r.json());
  } catch (e) { lost(e.message || 'Can\'t reach the player'); }
}
const send = (cmd, v) => call(`/cmd/${cmd}` + (v !== undefined ? `?v=${encodeURIComponent(v)}` : ''), { method: 'POST', headers: { 'X-VLC-Remote': '1' } });
document.querySelectorAll('[data-cmd]').forEach(b => b.addEventListener('click', () => send(b.dataset.cmd, b.dataset.v)));
function paintVolume() { const v = $('vol'); v.style.setProperty('--v', (100 * v.value / v.max) + '%'); $('pct').textContent = v.value; }
$('vol').addEventListener('input', () => { volumeBusy = Date.now() + 1500; paintVolume(); });
$('vol').addEventListener('change', () => { volumeBusy = Date.now() + 1500; send('volume', $('vol').value); });
const track = $('track');
const at = e => { const r = track.getBoundingClientRect(); return Math.min(1, Math.max(0, (e.clientX - r.left) / r.width)); };
track.addEventListener('pointerdown', e => { dragging = true; track.setPointerCapture(e.pointerId); $('fill').style.width = at(e) * 100 + '%'; });
track.addEventListener('pointermove', e => { if (dragging) $('fill').style.width = at(e) * 100 + '%'; });
track.addEventListener('pointerup', e => { if (!dragging) return; dragging = false; send('position', at(e)); });
const poll = () => call('/status');
poll();
setInterval(() => { if (!document.hidden) poll(); }, 1000);
</script>
</body>
</html>
""";
}
