(() => {
  'use strict';

  // audio/menu_click.wav and audio/music/** are extracted from this machine's own CS2 client with
  // Source2Viewer-CLI (see audio/NOTICE.txt): menu_click.wav is the game's own UI button-click sound;
  // music/<slug>.mp3 is that Music Kit's round-MVP sting; music/mainmenu/<slug>.mp3 is that kit's
  // looping main-menu track (only extracted for the 3 stock Valve kits — anything else falls back to
  // "default" = the default "Valve, Counter-Strike 2" kit, same as the real game would for an unowned one).
  //
  // Mirrors CS2 itself: the main-menu track loops as ambient background; selecting a match plays the
  // chosen kit's MVP anthem once, then the main-menu loop resumes automatically.
  const AUDIO_DIR = 'audio/';
  const CLICK_FILE = 'menu_click.wav';
  const STORAGE_KEY = 'aimdna.audio.v1';
  const MAIN_MENU_SLUGS = new Set(['valve_01', 'valve_02', 'valve_cs2_01']);

  function loadState() {
    try {
      const raw = localStorage.getItem(STORAGE_KEY);
      const parsed = raw ? JSON.parse(raw) : null;
      return {
        volume: typeof parsed?.volume === 'number' ? Math.max(0, Math.min(1, parsed.volume)) : 0.6,
        muted: !!parsed?.muted,
        // Ciche dźwięki interfejsu (najechanie, tyknięcia) — opcjonalne, domyślnie włączone.
        uiSfx: parsed?.uiSfx !== false,
      };
    } catch {
      return { volume: 0.6, muted: false, uiSfx: true };
    }
  }

  const state = loadState();
  const cache = new Map();
  let menuSlug = 'default';
  let menuTrack = null;
  let menuWanted = false; // the user (or a resume-after-MVP) asked for the loop; false once they stop it
  let mvpTrack = null;

  function saveState() {
    try {
      localStorage.setItem(STORAGE_KEY, JSON.stringify(state));
    } catch {
      // Private browsing / storage disabled — volume just won't persist across reloads.
    }
  }

  function effectiveVolume() {
    return state.muted ? 0 : state.volume;
  }

  function getAudio(relativePath) {
    let el = cache.get(relativePath);
    if (!el) {
      el = new Audio(AUDIO_DIR + relativePath);
      el.preload = 'none';
      cache.set(relativePath, el);
    }

    return el;
  }

  function mainMenuFile(slug) {
    return `music/mainmenu/${MAIN_MENU_SLUGS.has(slug) ? slug : 'default'}.mp3`;
  }

  function playOneShot(relativePath) {
    const volume = effectiveVolume();
    if (volume <= 0) {
      return;
    }

    const el = getAudio(relativePath);
    el.volume = volume;
    el.currentTime = 0;
    // Missing file / autoplay policy / no user gesture yet — stay silent, never throw into Blazor.
    el.play().catch(() => {});
  }

  function startMenuLoop() {
    if (menuTrack) {
      menuTrack.pause();
    }

    menuTrack = new Audio(AUDIO_DIR + mainMenuFile(menuSlug));
    menuTrack.loop = true;
    menuTrack.volume = effectiveVolume();
    menuTrack.play().catch(() => {});
  }

  function stopMenuLoop() {
    if (menuTrack) {
      menuTrack.pause();
      menuTrack = null;
    }
  }

  window.AimDnaAudio = {
    getVolume: () => state.volume,
    isMuted: () => state.muted,
    setVolume(value) {
      state.volume = Math.max(0, Math.min(1, Number(value) || 0));
      state.muted = false;
      saveState();
      if (menuTrack) menuTrack.volume = effectiveVolume();
      if (mvpTrack) mvpTrack.volume = effectiveVolume();
    },
    toggleMute() {
      state.muted = !state.muted;
      saveState();
      if (menuTrack) menuTrack.volume = effectiveVolume();
      if (mvpTrack) mvpTrack.volume = effectiveVolume();
      return state.muted;
    },
    playClick: () => { if (state.uiSfx) playOneShot(CLICK_FILE); },
    isUiSfx: () => state.uiSfx,
    toggleUiSfx() {
      state.uiSfx = !state.uiSfx;
      saveState();
      return state.uiSfx;
    },

    // Dodatkowe dźwięki UI z CS2 (najechanie, sukces, odkrycie przedmiotu, tyknięcie taśmy skrzynki).
    // Plik audio/ui_<nazwa>.wav, jeśli został wyciągnięty z klienta CS2 skryptem
    // scripts/Extract-CS2-UiSounds.ps1; inaczej krótki syntetyczny dźwięk z WebAudio w podobnym charakterze.
    playUi: (name, gain) => playUiSound(name, gain),

    // Which kit's tracks to use from now on (does not itself start anything).
    setMusicKit(slug) {
      menuSlug = slug || 'default';
      if (menuTrack && menuWanted) {
        startMenuLoop();
      }
    },

    // Ambient main-menu loop: on while browsing, off during the MVP sting. Also the manual ▶/⏹ control.
    playMenuLoop() {
      menuWanted = true;
      if (!mvpTrack) {
        startMenuLoop();
      }
    },
    stopMenuLoop() {
      menuWanted = false;
      stopMenuLoop();
    },
    isMenuLoopPlaying: () => menuWanted,

    // MVP anthem jak w CS2: 8-sekundowy fragment z płynnym wyciszeniem (GainNode.exponentialRampToValueAtTime),
    // potem wraca pętla menu (jeśli była włączona). Dashboard woła to tylko przy otwarciu wygranego meczu.
    playMvpOnce(slug) {
      stopMenuLoop();
      endMvp(true);
      const track = new Audio(`${AUDIO_DIR}music/${slug || menuSlug}.mp3`);
      mvpTrack = track;
      track.volume = effectiveVolume();
      const done = () => {
        if (mvpTrack !== track) return;
        endMvp(true);
        if (menuWanted) startMenuLoop();
      };
      const graph = routeMvp(track); // null = brak WebAudio (np. przed pierwszym kliknięciem) → fallback na volume
      track.addEventListener('ended', done);
      track.addEventListener('playing', () => {
        startEq(graph);
        if (graph) {
          const ac = graph.gain.context;
          const t = ac.currentTime;
          const fadeAt = t + (MVP_LENGTH_MS - MVP_FADE_MS) / 1000;
          graph.gain.gain.setValueAtTime(1, t);
          graph.gain.gain.setValueAtTime(1, fadeAt);
          graph.gain.gain.exponentialRampToValueAtTime(0.0001, fadeAt + MVP_FADE_MS / 1000);
          mvpTimers.push(setTimeout(done, MVP_LENGTH_MS + 60));
        } else {
          mvpTimers.push(setTimeout(() => fadeOut(track, MVP_FADE_MS, done), MVP_LENGTH_MS - MVP_FADE_MS));
        }
      }, { once: true });
      track.play().catch(() => {
        // Autoplay zablokowany albo brak pliku — nie zostawiamy pętli menu wstrzymanej na zawsze.
        done();
      });
    },
    stopMvp: () => endMvp(true),
  };

  // ---------------------------------------------------------------- MVP: 8 s, fade-out, equalizer
  const MVP_LENGTH_MS = 8000;
  const MVP_FADE_MS = 1600;
  let mvpTimers = [];
  let eqRaf = 0;
  const reduceMotion = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  // Fallback bez WebAudio: ta sama krzywa na track.volume.
  function fadeOut(track, ms, then) {
    const from = track.volume;
    const t0 = performance.now();
    const step = () => {
      if (mvpTrack !== track) return;
      const k = Math.min(1, (performance.now() - t0) / ms);
      track.volume = Math.max(0, from * Math.pow(0.0001, k));
      if (k < 1) mvpTimers.push(setTimeout(step, 50));
      else then();
    };
    step();
  }

  // element → GainNode (fade) → AnalyserNode (equalizer) → głośniki. Każdy <audio> można podpiąć tylko raz.
  function routeMvp(track) {
    const ac = audioCtx();
    if (!ac || ac.state !== 'running') return null;
    try {
      const gain = ac.createGain();
      const an = ac.createAnalyser();
      an.fftSize = 32;
      an.smoothingTimeConstant = 0.72;
      ac.createMediaElementSource(track).connect(gain);
      gain.connect(an);
      an.connect(ac.destination);
      return { gain, analyser: an, data: new Uint8Array(an.frequencyBinCount) };
    } catch {
      return null;
    }
  }

  function endMvp(stopTrack) {
    mvpTimers.forEach(clearTimeout);
    mvpTimers = [];
    if (stopTrack && mvpTrack) mvpTrack.pause();
    mvpTrack = null;
    stopEq();
  }

  // Equalizer obok nazwy zestawu: 3 słupki. Z AnalyserNode idą za muzyką; bez niego — krótka animacja CSS.
  // Pętla rAF działa tylko przez te 8 sekund MVP, potem nic nie liczy w tle.
  function bars() { return document.querySelectorAll('.mvp-eq i'); }

  function startEq(graph) {
    document.documentElement.classList.add('mvp-playing');
    if (reduceMotion || !graph) return;
    document.documentElement.classList.add('mvp-eq-live');
    const track = mvpTrack;
    const bands = [[0, 2], [2, 5], [5, 10]]; // bas / środek / góra z 16 koszyków
    const tick = () => {
      if (mvpTrack !== track) return;
      graph.analyser.getByteFrequencyData(graph.data);
      bars().forEach((b, i) => {
        const [a, z] = bands[i] || bands[bands.length - 1];
        let sum = 0;
        for (let j = a; j < z; j++) sum += graph.data[j] || 0;
        b.style.transform = 'scaleY(' + Math.max(0.15, sum / (z - a) / 255).toFixed(2) + ')';
      });
      eqRaf = requestAnimationFrame(tick);
    };
    eqRaf = requestAnimationFrame(tick);
  }

  function stopEq() {
    cancelAnimationFrame(eqRaf);
    eqRaf = 0;
    document.documentElement.classList.remove('mvp-playing', 'mvp-eq-live');
    bars().forEach((b) => { b.style.transform = ''; });
  }

  // Skrót M: wycisz / przywróć dźwięk (ten sam przycisk co w pasku, więc stan kontrolki zostaje zgodny).
  document.addEventListener('keydown', (e) => {
    if (e.key !== 'm' && e.key !== 'M') return;
    if (e.ctrlKey || e.metaKey || e.altKey || e.repeat) return;
    const t = e.target;
    if (t && (t.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName))) return;
    const btn = document.getElementById('volume-mute');
    if (btn) {
      e.preventDefault();
      btn.click();
    }
  });

  const UI_SOUNDS = ['hover', 'success', 'reveal', 'tick'];
  const uiFiles = new Map(); // name -> HTMLAudioElement | null (null = brak pliku, użyj syntezy)
  UI_SOUNDS.forEach((name) => {
    fetch(`${AUDIO_DIR}ui_${name}.wav`, { method: 'HEAD' })
      .then((r) => {
        // Brakujący plik może zostać przekierowany na stronę panelu (200 + HTML), więc sprawdzamy typ.
        const isAudio = r.ok && !r.redirected && (r.headers.get('content-type') || '').startsWith('audio');
        uiFiles.set(name, isAudio ? new Audio(`${AUDIO_DIR}ui_${name}.wav`) : null);
      })
      .catch(() => uiFiles.set(name, null));
  });

  let ctx = null;
  function audioCtx() {
    if (!ctx) {
      const Ctor = window.AudioContext || window.webkitAudioContext;
      if (!Ctor) return null;
      ctx = new Ctor();
    }
    if (ctx.state === 'suspended') ctx.resume().catch(() => {});
    return ctx;
  }

  function tone(ac, out, freq, start, dur, type, peak, freqEnd) {
    const osc = ac.createOscillator();
    const g = ac.createGain();
    osc.type = type;
    osc.frequency.setValueAtTime(freq, start);
    if (freqEnd) osc.frequency.exponentialRampToValueAtTime(freqEnd, start + dur);
    g.gain.setValueAtTime(0.0001, start);
    g.gain.exponentialRampToValueAtTime(peak, start + 0.008);
    g.gain.exponentialRampToValueAtTime(0.0001, start + dur);
    osc.connect(g).connect(out);
    osc.start(start);
    osc.stop(start + dur + 0.02);
  }

  function synth(name, volume) {
    const ac = audioCtx();
    if (!ac || ac.state !== 'running') return; // przed pierwszym kliknięciem przeglądarka blokuje dźwięk
    const out = ac.createGain();
    out.gain.value = volume;
    out.connect(ac.destination);
    const t = ac.currentTime;
    switch (name) {
      case 'hover':
        tone(ac, out, 2400, t, 0.035, 'triangle', 0.12, 1800);
        break;
      case 'tick':
        tone(ac, out, 1500, t, 0.03, 'square', 0.06, 900);
        break;
      case 'success':
        tone(ac, out, 660, t, 0.18, 'triangle', 0.35);
        tone(ac, out, 990, t + 0.09, 0.32, 'triangle', 0.3);
        tone(ac, out, 1320, t + 0.18, 0.4, 'sine', 0.18);
        break;
      case 'bomb':
        // Przytłumiony sygnał C4: krótki pisk przez filtr dolnoprzepustowy.
        {
          const lp = ac.createBiquadFilter();
          lp.type = 'lowpass';
          lp.frequency.value = 1400;
          lp.connect(out);
          tone(ac, lp, 1850, t, 0.07, 'square', 0.18);
          tone(ac, lp, 1850, t + 0.12, 0.05, 'square', 0.1);
        }
        break;
      case 'clutch':
        // Niski, narastający akcent napięcia.
        tone(ac, out, 110, t, 0.55, 'sine', 0.4, 165);
        tone(ac, out, 220, t + 0.05, 0.45, 'triangle', 0.12, 330);
        break;
      case 'reveal':
        [523, 659, 784, 1047, 1319].forEach((f, i) => tone(ac, out, f, t + i * 0.06, 0.5, 'sine', 0.22));
        tone(ac, out, 180, t, 0.5, 'sine', 0.25, 90);
        break;
      default:
        break;
    }
  }

  // Dźwięki „systemowe” (sukces, odkrycie skrzynki) grają zawsze; drobne SFX interfejsu tylko z włączonym przełącznikiem.
  const OPTIONAL_UI = new Set(['hover', 'tick', 'copy', 'bomb', 'clutch']);

  function playUiSound(name, gain) {
    if (!state.uiSfx && OPTIONAL_UI.has(name)) return;
    const volume = effectiveVolume() * (typeof gain === 'number' ? gain : 1);
    if (volume <= 0) return;
    if (name === 'copy') {
      // Klik z gry (menu_click.wav), ale bardzo cicho.
      const el = getAudio(CLICK_FILE).cloneNode();
      el.volume = Math.min(1, volume);
      el.play().catch(() => {});
      return;
    }
    const file = uiFiles.get(name);
    if (file) {
      const el = file.cloneNode();
      el.volume = Math.min(1, volume);
      el.play().catch(() => {});
      return;
    }
    synth(name, volume);
  }

  // Najechanie na elementy menu, jak w CS2. Cicho, bez powtórek przy ruchu po tym samym przycisku.
  let lastHover = null;
  let lastHoverAt = 0;
  document.addEventListener('pointerover', (e) => {
    if (e.pointerType && e.pointerType !== 'mouse') return;
    const el = e.target.closest('.nav-link, .btn, .rh-col, .rchip, .chip-link, .case-skip, .match-link, .eco-col');
    if (!el || el === lastHover) return;
    lastHover = el;
    const now = performance.now();
    if (now - lastHoverAt < 60) return;
    lastHoverAt = now;
    playUiSound('hover', 0.12); // 10–15% — ma być ledwo słyszalne
  });
  document.addEventListener('pointerout', (e) => {
    if (lastHover && !lastHover.contains(e.relatedTarget)) lastHover = null;
  });

  window.AimDnaClipboard = {
    async copy(text) {
      try {
        await navigator.clipboard.writeText(text);
        playUiSound('copy', 0.12); // kod celownika / share code skopiowany
        return true;
      } catch {
        return false;
      }
    },
  };

  // Click sound on real UI navigation — main nav links and match rows — same event CS2 itself uses for
  // switching between main-menu panels like Inventory or Watch. Capture phase so it fires even for plain
  // <a> navigations Blazor's enhanced navigation intercepts before a full click bubbles.
  // Kliknięcie ikony podłożenia / rozbrojenia bomby na osi czasu rundy: przytłumiony sygnał (~12%).
  document.addEventListener('click', (e) => {
    if (e.target.closest && e.target.closest('.tl .ev-bomb')) playUiSound('bomb', 0.12);
  });

  document.addEventListener('click', (e) => {
    if (e.target.closest('.nav-link, .match-link')) {
      window.AimDnaAudio.playClick();
    }
  }, true);
})();
