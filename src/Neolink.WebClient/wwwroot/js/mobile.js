// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
//
// Simplified touch-first mobile UI controller for /mobile.
// Completely standalone from desktop timeline/wall code so zero server or
// desktop changes are needed; reuses window.neolink.attach/detach for live MSE.

(function () {
    'use strict';

    const SPANS = [60, 180, 300, 600, 1800, 3600, 10800, 21600, 43200, 86400, 172800];
    const FINE_SCRUB_SPAN_SEC = 60; // full tile width = 60s fine scrubbing
    const FLING_TAU_MS = 320;       // exponential deceleration time constant (UniFi-like smooth coast)
    const FLING_MIN_VX = 0.14;      // px/ms (140 px/s) minimum release speed to trigger coast
    const FLING_MAX_VX = 4.0;       // px/ms (4000 px/s) velocity cap
    const FLING_STOP_VX = 0.02;     // px/ms (20 px/s) stop threshold
    const FLING_MAX_IDLE_MS = 85;   // no fling if finger paused before lifting
    const FLING_SAMPLE_WINDOW_MS = 110;
    const FLING_MIN_DIST_PX = 8;    // ignore micro-jitter taps when catching a fling
    const SPAN_LABELS = {
        60: '1 min',
        180: '3 min',
        300: '5 min',
        600: '10 min',
        1800: '30 min',
        3600: '1 h',
        10800: '3 h',
        21600: '6 h',
        43200: '12 h',
        86400: '24 h',
        172800: '48 h',
    };

    const LANDSCAPE_MQ = '(orientation: landscape) and (pointer: coarse), (orientation: landscape) and (max-height: 550px)';

    const pad2 = (n) => String(n).padStart(2, '0');
    const localDateKey = (ms) => {
        const d = new Date(ms);
        return `${d.getFullYear()}-${pad2(d.getMonth() + 1)}-${pad2(d.getDate())}`;
    };
    const localSecOfDay = (ms) => {
        const d = new Date(ms);
        return d.getHours() * 3600 + d.getMinutes() * 60 + d.getSeconds() + d.getMilliseconds() / 1000;
    };
    const fmtDateTime = (ms) => {
        const d = new Date(ms);
        return `${d.getDate()}. ${d.getMonth() + 1}. ${d.getFullYear()}  ${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`;
    };
    const setText = (id, txt) => {
        const el = document.getElementById(id);
        if (!el) return;
        if (el.firstChild && el.firstChild.nodeType === 3 && !el.firstChild.nextSibling)
            el.firstChild.nodeValue = txt;
        else
            el.textContent = txt;
    };

    // ---- Keyframe scrub WebSocket engine (WebCodecs + MSE fallback) ----
    const scrub = {
        server: '',
        token: '',
        cameras: [], // [{ name, canvasId, scrubVideoId }]
        camMap: new Map(),
        ws: null,
        wsUrl: null,
        unsupported: false,
        openedOnce: false,
        idleTimer: 0,
        lastSendAt: 0,
        lastReq: null, // { date, t }
        active: false,
        handoffTimer: 0,
        cams: new Map(),
        indexState: new Map(), // `${cam}|${date}` -> { pct, ready }
        prefetchedDays: new Set(),

        updateIndexPill() {
            const pill = document.getElementById('m-idx-pill');
            const txt = document.getElementById('m-idx-text');
            const fill = document.getElementById('m-idx-fill');
            if (!pill) return;
            const visible = new Set(this.cameras.map(c => c.name));
            let total = 0;
            let count = 0;
            let anyPending = false;
            for (const [k, v] of this.indexState.entries()) {
                const cam = k.split('|')[0];
                if (!visible.has(cam)) continue;
                count++;
                total += v.ready ? 100 : Math.max(0, Math.min(99, v.pct || 0));
                if (!v.ready) anyPending = true;
            }
            if (!anyPending || count === 0) {
                pill.hidden = true;
                return;
            }
            const avg = Math.round(total / count);
            pill.hidden = false;
            if (txt) txt.textContent = `Loading index… ${avg} %`;
            if (fill) fill.style.width = `${avg}%`;
        },

        prefetchDay(date) {
            if (!date || !this.cameras.length) return;
            const key = `${date}|${this.cameras.map(c => c.name).sort().join(',')}`;
            if (this.prefetchedDays.has(key)) return;
            this.prefetchedDays.add(key);
            if (!this.ensureSocket()) {
                this.pendingPrefetch = { date, cameras: this.cameras.map(c => c.name) };
                return;
            }
            this.sendPrefetchNow(date, this.cameras.map(c => c.name));
        },

        sendPrefetchNow(date, cameras) {
            if (!this.ws || this.ws.readyState !== WebSocket.OPEN || !cameras.length) return;
            try {
                this.ws.send(JSON.stringify({ type: 'prefetch', date, cameras }));
            } catch { }
        },

        hasWebCodecs() {
            return typeof VideoDecoder === 'function' && typeof EncodedVideoChunk === 'function';
        },

        camState(name) {
            let s = this.cams.get(name);
            if (!s) {
                s = {
                    name,
                    mode: this.hasWebCodecs() ? 'webcodecs' : 'mse',
                    lastReqKey: null,
                    wcDecoder: null,
                    wcReady: false,
                    wcConfigId: 0,
                    wcPending: null,
                    mseVideo: null,
                    mseDoneFn: null,
                    mseErrFn: null,
                    mseMs: null,
                    mseUrl: null,
                    mseSb: null,
                    mseQueue: [],
                    mseConfigId: 0,
                    mseBusy: false,
                    mseOp: null,
                    mseDecoding: false,
                    mseDecodeTimer: 0,
                };
                this.cams.set(name, s);
            }
            return s;
        },

        b64ToBytes(b64) {
            const bin = atob(b64);
            const arr = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) arr[i] = bin.charCodeAt(i);
            return arr;
        },

        buildWsUrl() {
            const u = new URL(this.server || location.origin, location.origin);
            const wsBase = (u.origin + u.pathname.replace(/\/+$/, '')).replace(/^https:/i, 'wss:').replace(/^http:/i, 'ws:');
            const tok = this.token ? `?token=${encodeURIComponent(this.token)}` : '';
            return `${wsBase}/api/timeline/scrub${tok}`;
        },

        bumpIdle() {
            clearTimeout(this.idleTimer);
            this.idleTimer = setTimeout(() => this.closeSocket(), 60000);
        },

        ensureSocket() {
            if (this.unsupported || !this.cameras.length) return false;
            const url = this.buildWsUrl();
            if (this.ws && this.wsUrl === url && (this.ws.readyState === WebSocket.OPEN || this.ws.readyState === WebSocket.CONNECTING)) {
                this.bumpIdle();
                return this.ws.readyState === WebSocket.OPEN;
            }
            this.closeSocket();
            this.wsUrl = url;
            const ws = new WebSocket(url);
            ws.binaryType = 'arraybuffer';
            this.ws = ws;
            this.openedOnce = false;
            ws.onopen = () => {
                if (this.ws !== ws) return;
                this.openedOnce = true;
                this.bumpIdle();
                if (this.pendingPrefetch) {
                    const pf = this.pendingPrefetch;
                    this.pendingPrefetch = null;
                    this.sendPrefetchNow(pf.date, pf.cameras);
                }
                if (this.lastReq) this.sendAll(this.lastReq.date, this.lastReq.t, true);
            };
            ws.onmessage = (ev) => {
                if (this.ws !== ws) return;
                this.bumpIdle();
                if (typeof ev.data === 'string') {
                    try { this.onText(JSON.parse(ev.data)); } catch { }
                } else if (ev.data instanceof ArrayBuffer) {
                    this.onBinary(ev.data);
                }
            };
            ws.onclose = () => {
                if (this.ws === ws) {
                    this.ws = null;
                    for (const st of this.cams.values()) {
                        st.mseConfigId = 0;
                        st.wcConfigId = 0;
                    }
                    if (!this.openedOnce) {
                        // Server has no /api/timeline/scrub endpoint (e.g. merged without scrubbing PR).
                        this.unsupported = true;
                        return;
                    }
                    if (this.active) {
                        document.querySelectorAll('.m-tile').forEach(t => showTileDiag(t, 'Scrub WS disconnected'));
                    }
                }
            };
            ws.onerror = () => { try { ws.close(); } catch { } };
            this.bumpIdle();
            return false;
        },

        closeSocket() {
            clearTimeout(this.idleTimer);
            for (const st of this.cams.values()) {
                st.mseConfigId = 0;
                st.wcConfigId = 0;
            }
            if (this.ws) {
                const ws = this.ws;
                this.ws = null;
                try { ws.close(); } catch { }
            }
        },

        sendAll(date, t, force) {
            const now = performance.now();
            if (!force && now - this.lastSendAt < 25) return;
            this.lastSendAt = now;
            this.lastReq = { date, t };
            if (!this.ensureSocket()) return;
            for (const c of this.cameras) {
                const st = this.camState(c.name);
                st.lastReqKey = `${date}:${t}`;
                this.sendCam(st, date, t);
            }
        },

        sendCam(st, date, t) {
            if (!this.ws || this.ws.readyState !== WebSocket.OPEN) return;
            try {
                this.ws.send(JSON.stringify({ camera: st.name, date, t, mode: st.mode }));
            } catch { }
        },

        getElements(camName) {
            const info = this.camMap.get(camName);
            const canvas = info ? document.getElementById(info.canvasId) : null;
            const sv = info ? document.getElementById(info.scrubVideoId) : null;
            const tile = (canvas || sv)?.closest('.m-tile') || null;
            return { canvas, sv, tile };
        },

        drawSource(camName, src, w, h) {
            if (!this.active && !this.handoffTimer) return;
            const { canvas, tile } = this.getElements(camName);
            if (!canvas || !tile || !w || !h) return;
            if (canvas.width !== w) canvas.width = w;
            if (canvas.height !== h) canvas.height = h;
            const ctx = canvas.getContext('2d');
            if (ctx) ctx.drawImage(src, 0, 0, w, h);
            tile.classList.remove('m-scrub-gap', 'm-scrub-mse-active');
            tile.classList.add('m-scrub-active');
        },

        showMseVideo(camName) {
            if (!this.active && !this.handoffTimer) return;
            const { sv, tile } = this.getElements(camName);
            if (!sv || !tile || sv.readyState < 2 || !sv.videoWidth) return;
            tile.classList.remove('m-scrub-gap', 'm-scrub-active');
            tile.classList.add('m-scrub-mse-active');
        },

        onText(msg) {
            if (!msg) return;
            if (msg.type === 'index' && msg.camera && msg.date) {
                const key = `${msg.camera}|${msg.date}`;
                if (msg.ready) this.indexState.set(key, { pct: 100, ready: true });
                else this.indexState.set(key, { pct: msg.pct || 0, ready: false });
                this.updateIndexPill();
                return;
            }
            if (!msg.camera) return;
            if (msg.type === 'disabled') {
                const { tile } = this.getElements(msg.camera);
                if (tile) this.clearTileHandoff(tile);
                return;
            }
            if (msg.type === 'gap') {
                if (this.active) {
                    const { tile } = this.getElements(msg.camera);
                    if (tile) {
                        tile.classList.add('m-scrub-gap');
                        showTileDiag(tile, 'Scrub: no recording at this time');
                    }
                }
                return;
            }
            if (msg.type !== 'config') return;
            const st = this.camState(msg.camera);
            if (msg.description != null) this.configureWebCodecs(st, msg);
            else if (msg.init != null) this.configureMse(st, msg);
        },

        configureWebCodecs(st, msg) {
            if (!this.hasWebCodecs()) { this.switchToMse(st); return; }
            const cfg = { codec: msg.codec, description: this.b64ToBytes(msg.description) };
            if (msg.width > 0) cfg.codedWidth = msg.width;
            if (msg.height > 0) cfg.codedHeight = msg.height;
            const cfgId = msg.configId;
            st.wcReady = false;
            VideoDecoder.isConfigSupported(cfg).then((res) => {
                if (!res.supported) { this.switchToMse(st); return; }
                if (st.wcDecoder) { try { st.wcDecoder.close(); } catch { } st.wcDecoder = null; }
                const dec = new VideoDecoder({
                    output: (frame) => {
                        try {
                            this.drawSource(st.name, frame, frame.displayWidth || frame.codedWidth, frame.displayHeight || frame.codedHeight);
                        } finally {
                            frame.close();
                        }
                    },
                    error: () => this.switchToMse(st),
                });
                dec.configure(cfg);
                st.wcDecoder = dec;
                st.wcConfigId = cfgId;
                st.wcReady = true;
                if (st.wcPending && st.wcPending.configId === cfgId) {
                    const p = st.wcPending;
                    st.wcPending = null;
                    try {
                        dec.decode(new EncodedVideoChunk({ type: 'key', timestamp: p.seq * 1000, data: p.payload }));
                    } catch { this.switchToMse(st); }
                }
            }).catch(() => this.switchToMse(st));
        },

        switchToMse(st) {
            if (st.wcDecoder) { try { st.wcDecoder.close(); } catch { } st.wcDecoder = null; }
            st.wcReady = false;
            if (st.mode !== 'mse') {
                st.mode = 'mse';
                if (this.lastReq) this.sendCam(st, this.lastReq.date, this.lastReq.t);
            }
        },

        disposeMse(st) {
            clearTimeout(st.mseDecodeTimer);
            st.mseDecodeTimer = 0;
            st.mseDecoding = false;
            st.mseOp = null;
            st.mseQueue = [];
            st.mseBusy = false;
            st.mseSb = null;
            if (st.mseVideo) {
                const v = st.mseVideo;
                if (st.mseDoneFn) {
                    v.removeEventListener('seeked', st.mseDoneFn);
                    v.removeEventListener('loadeddata', st.mseDoneFn);
                    st.mseDoneFn = null;
                }
                if (st.mseErrFn) {
                    v.removeEventListener('error', st.mseErrFn);
                    st.mseErrFn = null;
                }
                try { v.pause(); v.removeAttribute('src'); v.load(); } catch { }
                st.mseVideo = null;
            }
            if (st.mseUrl) { try { URL.revokeObjectURL(st.mseUrl); } catch { } st.mseUrl = null; }
            st.mseMs = null;
        },

        configureMse(st, msg) {
            this.disposeMse(st);
            const MS = window.ManagedMediaSource || window.MediaSource;
            if (!MS || !MS.isTypeSupported(msg.mime)) return;
            const { sv: v } = this.getElements(st.name);
            if (!v) return;
            v.muted = true;
            v.playsInline = true;
            if ('disableRemotePlayback' in v) v.disableRemotePlayback = true;
            const ms = new MS();
            const url = URL.createObjectURL(ms);
            st.mseVideo = v;
            st.mseMs = ms;
            st.mseUrl = url;
            st.mseConfigId = msg.configId;
            st.mseDecoding = false;
            st.mseOp = null;

            const completeDecode = (fromTimeout) => {
                if (st.mseVideo !== v) return;
                if (v.readyState >= 2 && v.videoWidth > 0)
                    this.showMseVideo(st.name);
                if (!st.mseDecoding) return;
                if (!fromTimeout && (v.seeking || v.readyState < 2 || !v.videoWidth)) return;
                clearTimeout(st.mseDecodeTimer);
                st.mseDecodeTimer = 0;
                st.mseDecoding = false;
                this.pumpMse(st);
            };
            const onReady = () => completeDecode(false);
            const onErr = () => {
                const { tile } = this.getElements(st.name);
                if (tile) showTileDiag(tile, `Scrub MSE error (${v.error?.code || 'decode'})`);
                completeDecode(true);
            };
            st.mseDoneFn = onReady;
            st.mseErrFn = onErr;
            v.addEventListener('seeked', onReady);
            v.addEventListener('loadeddata', onReady);
            v.addEventListener('error', onErr);

            ms.addEventListener('sourceopen', () => {
                if (st.mseMs !== ms || st.mseSb) return;
                try {
                    const sb = ms.addSourceBuffer(msg.mime);
                    try { sb.mode = 'sequence'; } catch { }
                    st.mseSb = sb;
                    sb.addEventListener('updateend', () => {
                        const op = st.mseOp;
                        st.mseOp = null;
                        st.mseBusy = false;
                        if (st.mseMs !== ms || st.mseSb !== sb) return;
                        if (op === 'frame') {
                            try { if (ms.readyState === 'open') ms.endOfStream(); } catch { }
                            if (sb.buffered.length > 0) {
                                const end = sb.buffered.end(sb.buffered.length - 1);
                                const start = sb.buffered.start(sb.buffered.length - 1);
                                const target = Math.max(start, end - 0.015);
                                st.mseDecoding = true;
                                clearTimeout(st.mseDecodeTimer);
                                st.mseDecodeTimer = setTimeout(() => completeDecode(true), 300);
                                try {
                                    v.currentTime = target;
                                    if (!v.seeking && v.readyState >= 2 && Math.abs(v.currentTime - target) <= 0.002)
                                        completeDecode(false);
                                } catch { completeDecode(true); }
                                return;
                            }
                        }
                        this.pumpMse(st);
                    });
                    this.pumpMse(st);
                } catch { }
            }, { once: true });
            st.mseQueue.push({ buf: this.b64ToBytes(msg.init), seq: 0, isInit: true });
            v.src = url;
        },

        pumpMse(st) {
            const sb = st.mseSb;
            if (!sb || st.mseBusy || st.mseDecoding || sb.updating || !st.mseQueue.length) return;
            const next = st.mseQueue[0];
            if (!next.isInit) {
                try {
                    if (sb.buffered.length > 0) {
                        const s0 = sb.buffered.start(0);
                        const e1 = sb.buffered.end(sb.buffered.length - 1);
                        if (e1 - s0 > 10.0) {
                            st.mseBusy = true;
                            st.mseOp = 'remove';
                            sb.remove(s0, e1 - 1.0);
                            return;
                        }
                    }
                } catch {
                    st.mseBusy = false;
                    st.mseOp = null;
                }
            }
            const item = st.mseQueue.shift();
            st.mseBusy = true;
            st.mseOp = item.isInit ? 'init' : 'frame';
            try {
                sb.appendBuffer(item.buf);
            } catch {
                st.mseBusy = false;
                st.mseOp = null;
                try {
                    if (!item.isInit && sb.buffered.length > 0) {
                        const s0 = sb.buffered.start(0);
                        const e1 = sb.buffered.end(sb.buffered.length - 1);
                        if (e1 - s0 > 0.2) {
                            st.mseQueue.unshift(item);
                            st.mseBusy = true;
                            st.mseOp = 'remove';
                            sb.remove(s0, e1 - 0.1);
                        }
                    }
                } catch {
                    st.mseBusy = false;
                    st.mseOp = null;
                }
            }
        },

        onBinary(ab) {
            if (ab.byteLength < 20) return;
            const view = new DataView(ab);
            if (view.getUint8(0) !== 1) return;
            const camLen = view.getUint16(1, true);
            if (3 + camLen + 16 > ab.byteLength) return;
            const camName = new TextDecoder().decode(new Uint8Array(ab, 3, camLen));
            const off = 3 + camLen;
            const configId = view.getUint32(off, true);
            const seq = view.getUint32(off + 12, true);
            const payload = new Uint8Array(ab, off + 16);
            const st = this.cams.get(camName);
            if (!st) return;
            if (st.mode === 'webcodecs') {
                if (!st.wcDecoder || !st.wcReady || st.wcConfigId !== configId) {
                    st.wcPending = { configId, seq, payload };
                    return;
                }
                if (st.wcDecoder.decodeQueueSize > 1) return;
                try {
                    st.wcDecoder.decode(new EncodedVideoChunk({ type: 'key', timestamp: seq * 1000, data: payload }));
                } catch { this.switchToMse(st); }
            } else {
                if (st.mseConfigId !== configId) return;
                if (st.mseQueue.length > 0 && !st.mseQueue[st.mseQueue.length - 1].isInit)
                    st.mseQueue[st.mseQueue.length - 1] = { buf: payload, seq, isInit: false };
                else
                    st.mseQueue.push({ buf: payload, seq, isInit: false });
                this.pumpMse(st);
            }
        },

        clearTileHandoff(tile) {
            if (!tile) return;
            if (tile._mHandoffCleanup) tile._mHandoffCleanup();
            tile.classList.remove('m-scrub-active', 'm-scrub-mse-active', 'm-scrub-gap');
        },

        disposeAll() {
            clearTimeout(this.handoffTimer);
            this.handoffTimer = 0;
            this.active = false;
            this.lastReq = null;
            this.pendingPrefetch = null;
            this.prefetchedDays.clear();
            this.indexState.clear();
            this.updateIndexPill();
            this.closeSocket();
            for (const st of this.cams.values()) {
                if (st.wcDecoder) { try { st.wcDecoder.close(); } catch { } }
                this.disposeMse(st);
            }
            this.cams.clear();
            document.querySelectorAll('.m-tile.m-scrub-active, .m-tile.m-scrub-mse-active, .m-tile.m-scrub-gap').forEach(t => this.clearTileHandoff(t));
        },
    };

    // ---- Main mobile controller ----
    const state = {
        dotnetRef: null,
        initialized: false,
        mode: 'live',          // 'live' | 'playback'
        paused: false,
        spanSec: 1800,         // default 30 min
        centerMs: Date.now(),
        dragging: false,
        flinging: false,
        flingRaf: 0,
        eventsByCam: new Map(), // camName -> [{ startMs, endMs, label }]
        camColors: new Map(),   // camName -> '#...'
        visibleCams: [],        // [camName, ...]
        camZooms: new WeakMap(), // tile -> { z, tx, ty, mainActive }
        requestedDays: new Set(),
        clockTimer: 0,
        ovTimer: 0,
        ovShown: true,
        isLandscape: false,
        mq: null,
        mqHandler: null,
        tlCanvas: null,
        tlCleanup: null,
        tileCleanups: [],
        lastActiveEvJson: '',
    };

    function notifyOverlayActivity() {
        const root = document.querySelector('.m-root');
        if (!root) return;
        state.ovShown = true;
        root.classList.add('m-ov-show');
        clearTimeout(state.ovTimer);
        if (state.isLandscape && !state.dragging && !state.flinging) {
            state.ovTimer = setTimeout(() => {
                if (state.isLandscape && !state.dragging && !state.flinging) {
                    state.ovShown = false;
                    root.classList.remove('m-ov-show');
                }
            }, 3500);
        }
    }

    let fsHintTimer = 0;
    function showFsHint(msg) {
        const el = document.getElementById('m-fs-hint');
        if (!el) return;
        el.textContent = msg;
        el.hidden = false;
        clearTimeout(fsHintTimer);
        fsHintTimer = setTimeout(() => { el.hidden = true; }, 4500);
    }

    function syncFsClass() {
        const active = !!(document.fullscreenElement || document.webkitFullscreenElement);
        document.getElementById('m-root')?.classList.toggle('m-is-fs', active);
    }

    function tryEnterFullscreen(showError) {
        if (!state.isLandscape) return;
        if (document.fullscreenElement || document.webkitFullscreenElement) {
            syncFsClass();
            return;
        }
        const el = document.documentElement;
        const req = el.requestFullscreen || el.webkitRequestFullscreen;
        if (!req) {
            if (showError) showFsHint('This browser does not support the Fullscreen API.');
            return;
        }
        try {
            const p = req.call(el, { navigationUI: 'hide' });
            if (p && typeof p.then === 'function') {
                p.then(() => syncFsClass()).catch(() => {
                    // Retry without options dictionary (older Android/Chrome builds)
                    try {
                        const p2 = req.call(el);
                        if (p2 && typeof p2.then === 'function') {
                            p2.then(() => syncFsClass()).catch(err => {
                                if (showError) showFsHint(`Cannot enter fullscreen (${err?.name || 'blocked'}).`);
                            });
                        }
                    } catch (err2) {
                        if (showError) showFsHint(`Cannot enter fullscreen (${err2?.name || 'blocked'}).`);
                    }
                });
            }
        } catch {
            try {
                req.call(el);
            } catch (err2) {
                if (showError) showFsHint(`Cannot enter fullscreen (${err2?.name || 'blocked'}).`);
            }
        }
    }

    function showScrubText(tile, text, autoHideMs) {
        if (!tile) return;
        const el = tile.querySelector('.m-scrub-delta');
        if (!el) return;
        el.textContent = text;
        el.hidden = false;
        clearTimeout(el._mHideTimer);
        if (autoHideMs > 0) {
            el._mHideTimer = setTimeout(() => { el.hidden = true; }, autoHideMs);
        }
    }

    function showScrubDelta(tile, deltaMs, autoHideMs) {
        const sec = Math.round(deltaMs / 1000);
        showScrubText(tile, `${sec > 0 ? '+' : ''}${sec} s`, autoHideMs);
    }

    function hideScrubDelta(tile) {
        const list = tile ? [tile.querySelector('.m-scrub-delta')] : [...document.querySelectorAll('.m-scrub-delta')];
        for (const el of list) {
            if (!el) continue;
            clearTimeout(el._mHideTimer);
            el.hidden = true;
        }
    }

    function showTileDiag(tile, msg) {
        if (!tile || !msg) return;
        const el = tile.querySelector('.m-diag-pill');
        if (!el) return;
        el.textContent = msg;
        el.hidden = false;
        const now = performance.now();
        el._mHideAt = now + 3000;
        clearTimeout(el._mDiagTimer);
        el._mDiagTimer = setTimeout(() => {
            if (performance.now() >= (el._mHideAt || 0) - 20) el.hidden = true;
        }, 3050);
    }

    function bindVideoDiagnostics(tile) {
        const lv = tile.querySelector('.m-live-video');
        if (lv && !lv.dataset.mDiagHook) {
            lv.dataset.mDiagHook = '1';
            let waitTimer = 0;
            lv.addEventListener('error', () => {
                if (state.mode === 'live') showTileDiag(tile, `Live error (${lv.error?.code || 'stream'})`);
            });
            lv.addEventListener('stalled', () => {
                if (state.mode === 'live' && lv.dataset.mUrl) showTileDiag(tile, 'Live: stream stalled');
            });
            lv.addEventListener('waiting', () => {
                clearTimeout(waitTimer);
                waitTimer = setTimeout(() => {
                    if (state.mode === 'live' && lv.readyState < 2 && !lv.paused)
                        showTileDiag(tile, 'Live: loading stream…');
                }, 450);
            });
            lv.addEventListener('playing', () => clearTimeout(waitTimer));
            lv.addEventListener('emptied', () => {
                clearTimeout(waitTimer);
                if (state.mode === 'live' && state.initialized)
                    showTileDiag(tile, 'Live: stream disconnected / switching');
            });
        }
        const pv = tile.querySelector('.m-pb-video');
        if (pv && !pv.dataset.mDiagHook) {
            pv.dataset.mDiagHook = '1';
            let pbWaitTimer = 0;
            pv.addEventListener('error', () => {
                if (state.mode === 'playback') showTileDiag(tile, `Playback error (${pv.error?.code || 'video'})`);
            });
            pv.addEventListener('stalled', () => {
                if (state.mode === 'playback' && pv.dataset.mUrl) showTileDiag(tile, 'Playback: stream stalled');
            });
            pv.addEventListener('waiting', () => {
                clearTimeout(pbWaitTimer);
                pbWaitTimer = setTimeout(() => {
                    if (state.mode === 'playback' && pv.dataset.mUrl && (pv.seeking || pv.readyState < 2))
                        showTileDiag(tile, 'Playback: seeking / loading…');
                }, 550);
            });
            pv.addEventListener('playing', () => clearTimeout(pbWaitTimer));
            pv.addEventListener('seeked', () => clearTimeout(pbWaitTimer));
        }
    }

    function jumpToMs(tile, targetMs, pillText) {
        cancelFling();
        const nowMs = Date.now();
        const clamped = Math.min(nowMs, targetMs);
        if (pillText) showScrubText(tile, pillText, 1400);

        if (nowMs - clamped <= 2000) {
            window.neolinkMobile.goLive();
            return;
        }
        state.centerMs = clamped;
        if (state.mode === 'live') {
            state.mode = 'playback';
            document.querySelector('.m-root')?.classList.add('mode-playback');
            if (state.dotnetRef)
                state.dotnetRef.invokeMethodAsync('OnModeChanged', 'playback', state.centerMs).catch(() => { });
        }
        const dateStr = localDateKey(state.centerMs);
        const sec = localSecOfDay(state.centerMs);
        scrub.active = true;
        scrub.sendAll(dateStr, sec, true);
        clearTimeout(scrub.handoffTimer);
        const commitMs = state.centerMs;
        scrub.handoffTimer = setTimeout(() => {
            scrub.handoffTimer = 0;
            scrub.active = false;
            if (state.dotnetRef)
                state.dotnetRef.invokeMethodAsync('OnScrubCommit', commitMs).catch(() => { });
        }, 120);
        updateClockDisplays();
        updateActiveEventBadges();
        checkNeededDays();
        drawTimeline();
    }

    function jumpRelativeSeconds(tile, deltaSec) {
        const nowMs = Date.now();
        const curMs = state.mode === 'live' ? nowMs : state.centerMs;
        const targetMs = Math.min(nowMs, curMs + deltaSec * 1000);
        const shownSec = Math.round((targetMs - curMs || deltaSec * 1000) / 1000);
        jumpToMs(tile, targetMs, `${shownSec > 0 ? '+' : ''}${shownSec} s`);
    }

    function jumpRelativeEvent(tile, dir) {
        const cam = tile?.dataset?.cam;
        if (!cam) return;
        const list = state.eventsByCam.get(cam) || [];
        const nowMs = Date.now();
        const curMs = state.mode === 'live' ? nowMs : state.centerMs;
        let pick = null;
        if (dir < 0) {
            const grace = state.mode === 'live' ? 12000 : 500;
            // If currently inside one (or overlapping) motion event(s), jump strictly before
            // the earliest startMs of the active event(s) instead of restarting the same one.
            let activeStartMs = null;
            for (let i = 0; i < list.length; i++) {
                const ev = list[i];
                if (curMs >= ev.startMs - 500 && curMs <= ev.endMs + grace) {
                    if (activeStartMs === null || ev.startMs < activeStartMs) activeStartMs = ev.startMs;
                }
            }
            const cutoffMs = activeStartMs !== null ? activeStartMs - 500 : curMs - 2000;
            for (let i = list.length - 1; i >= 0; i--) {
                if (list[i].startMs < cutoffMs) { pick = list[i]; break; }
            }
        } else {
            for (let i = 0; i < list.length; i++) {
                if (list[i].startMs > curMs + 1500 && list[i].startMs <= nowMs) { pick = list[i]; break; }
            }
        }
        if (!pick) {
            showTileDiag(tile, dir < 0 ? 'No previous motion' : 'No next motion');
            return;
        }
        const d = new Date(pick.startMs);
        const lbl = `${pick.label || 'Motion'} ${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`;
        jumpToMs(tile, pick.startMs, lbl);
    }

    function tryExitFullscreen() {
        const fsEl = document.fullscreenElement || document.webkitFullscreenElement;
        if (!fsEl) return;
        const ex = document.exitFullscreen || document.webkitExitFullscreen;
        if (ex) {
            try {
                const p = ex.call(document);
                if (p && typeof p.catch === 'function') p.catch(() => { });
            } catch { }
        }
    }

    function setPaused(paused) {
        state.paused = !!paused;
        document.getElementById('m-root')?.classList.toggle('m-paused', state.paused);
        document.querySelectorAll('.m-pb-video').forEach(v => {
            try {
                if (state.paused) { if (!v.paused) v.pause(); }
                else if (state.mode === 'playback' && v.dataset.mUrl) v.play().catch(() => { });
            } catch { }
        });
        if (state.dotnetRef)
            state.dotnetRef.invokeMethodAsync('OnPausedChanged', state.paused).catch(() => { });
    }

    function togglePause(tile) {
        cancelFling();
        bumpTileCtrl(tile);
        if (state.mode === 'live') {
            // Pause right here: freeze current frame as playback at now - 2s
            const targetMs = Date.now() - 2500;
            state.centerMs = targetMs;
            state.mode = 'playback';
            document.querySelector('.m-root')?.classList.add('mode-playback');
            if (state.dotnetRef)
                state.dotnetRef.invokeMethodAsync('OnModeChanged', 'playback', targetMs).catch(() => { });
            setPaused(true);
            scrub.active = true;
            scrub.sendAll(localDateKey(targetMs), localSecOfDay(targetMs), true);
            clearTimeout(scrub.handoffTimer);
            scrub.handoffTimer = setTimeout(() => {
                scrub.handoffTimer = 0;
                scrub.active = false;
                if (state.dotnetRef)
                    state.dotnetRef.invokeMethodAsync('OnScrubCommit', targetMs).catch(() => { });
            }, 120);
            updateClockDisplays();
            updateActiveEventBadges();
            drawTimeline();
            return;
        }
        setPaused(!state.paused);
    }

    function bumpTileCtrl(tile) {
        if (!tile) return;
        if (state.isLandscape) {
            notifyOverlayActivity();
            return;
        }
        document.querySelectorAll('.m-tile.m-ctrl-show').forEach(t => {
            if (t !== tile) {
                t.classList.remove('m-ctrl-show');
                clearTimeout(t._mCtrlTimer);
            }
        });
        tile.classList.add('m-ctrl-show');
        clearTimeout(tile._mCtrlTimer);
        if (!state.paused) {
            tile._mCtrlTimer = setTimeout(() => tile.classList.remove('m-ctrl-show'), 3500);
        }
    }

    function toggleTileCtrl(tile) {
        if (!tile) return;
        if (tile.classList.contains('m-ctrl-show')) {
            tile.classList.remove('m-ctrl-show');
            clearTimeout(tile._mCtrlTimer);
        } else {
            bumpTileCtrl(tile);
        }
    }

    function toggleOverlay() {
        const root = document.querySelector('.m-root');
        if (!root || !state.isLandscape) return;
        if (state.ovShown) {
            state.ovShown = false;
            clearTimeout(state.ovTimer);
            root.classList.remove('m-ov-show');
        } else {
            notifyOverlayActivity();
        }
    }

    function checkNeededDays() {
        if (!state.dotnetRef) return;
        const halfMs = (state.spanSec * 1000) / 2;
        const padMs = Math.max(halfMs, 3 * 3600 * 1000);
        const startMs = state.centerMs - halfMs - padMs;
        const endMs = Math.min(Date.now(), state.centerMs + halfMs + padMs);
        const missing = [];
        const d = new Date(startMs);
        d.setHours(0, 0, 0, 0);
        while (d.getTime() <= endMs) {
            const key = localDateKey(d.getTime());
            if (!state.requestedDays.has(key)) {
                state.requestedDays.add(key);
                missing.push(key);
            }
            d.setDate(d.getDate() + 1);
        }
        if (missing.length) {
            state.dotnetRef.invokeMethodAsync('OnDaysNeeded', missing).catch(() => { });
        }
    }

    function updateClockDisplays() {
        const txt = fmtDateTime(state.mode === 'live' ? Date.now() : state.centerMs);
        setText('m-clock-text', txt);
        setText('m-fs-clock-text', txt);
    }

    function updateActiveEventBadges() {
        const nowMs = state.mode === 'live' ? Date.now() : state.centerMs;
        const active = {};
        for (const cam of state.visibleCams) {
            const list = state.eventsByCam.get(cam);
            if (!list) continue;
            // In live mode, match events whose endMs is within the last 12s (ongoing or just ended)
            const grace = state.mode === 'live' ? 12000 : 0;
            for (let i = list.length - 1; i >= 0; i--) {
                const ev = list[i];
                if (nowMs >= ev.startMs && nowMs <= ev.endMs + grace) {
                    active[cam] = ev.label;
                    break;
                }
            }
        }
        const json = JSON.stringify(active);
        if (json !== state.lastActiveEvJson) {
            state.lastActiveEvJson = json;
            if (state.dotnetRef)
                state.dotnetRef.invokeMethodAsync('OnActiveEvents', active).catch(() => { });
        }
    }

    function drawTimeline() {
        const cv = state.tlCanvas;
        if (!cv) return;
        const rect = cv.getBoundingClientRect();
        if (rect.width <= 0 || rect.height <= 0) return;
        const dpr = Math.min(window.devicePixelRatio || 1, 2);
        const W = Math.round(rect.width);
        const H = Math.round(rect.height);
        if (cv.width !== W * dpr || cv.height !== H * dpr) {
            cv.width = W * dpr;
            cv.height = H * dpr;
        }
        const ctx = cv.getContext('2d');
        ctx.save();
        ctx.scale(dpr, dpr);
        ctx.clearRect(0, 0, W, H);

        const nowMs = Date.now();
        if (state.mode === 'live') state.centerMs = nowMs;

        const spanMs = state.spanSec * 1000;
        const startMs = state.centerMs - spanMs / 2;
        const endMs = state.centerMs + spanMs / 2;
        const xOf = (ms) => ((ms - startMs) / spanMs) * W;

        // Future shaded region right of "now"
        const nowX = xOf(nowMs);
        if (nowX < W) {
            ctx.fillStyle = 'rgba(0, 0, 0, 0.36)';
            ctx.fillRect(Math.max(0, nowX), 0, W - Math.max(0, nowX), H);
            if (nowX >= 0 && nowX <= W) {
                ctx.fillStyle = 'rgba(53, 211, 146, 0.45)';
                ctx.fillRect(nowX - 0.5, 0, 1.5, H);
            }
        }

        // Ruler ticks (choose clean interval fitting mobile width)
        const steps = [10, 30, 60, 300, 600, 900, 1800, 3600, 7200, 10800, 21600, 43200, 86400];
        let majorSec = 86400;
        for (const s of steps) {
            if (state.spanSec / s <= 7) { majorSec = s; break; }
        }
        const minorSec = majorSec >= 3600 ? majorSec / 4 : (majorSec === 30 ? 5 : majorSec / 5);
        const tzOffMs = new Date().getTimezoneOffset() * 60000;

        ctx.font = '10px "Segoe UI", system-ui, sans-serif';
        ctx.textAlign = 'center';
        ctx.textBaseline = 'top';

        // Minor ticks aligned to local time
        const firstLocal = Math.floor((startMs - tzOffMs) / (minorSec * 1000)) * minorSec * 1000 + tzOffMs;
        for (let ms = firstLocal; ms <= endMs; ms += minorSec * 1000) {
            const x = xOf(ms);
            if (x < -30 || x > W + 30) continue;
            const d = new Date(ms);
            const localSec = d.getHours() * 3600 + d.getMinutes() * 60 + d.getSeconds();
            const isMajor = (localSec % majorSec) === 0;
            const isMidnight = localSec === 0;
            ctx.fillStyle = isMidnight ? 'rgba(255,255,255,0.45)' : isMajor ? 'rgba(255,255,255,0.22)' : 'rgba(255,255,255,0.1)';
            const isCompact = H < 45;
            ctx.fillRect(Math.round(x), isMidnight ? 0 : isMajor ? (isCompact ? 11 : 12) : (isCompact ? 13 : 15), 1, isMidnight ? H : isMajor ? (isCompact ? 4 : 6) : 3);
            if (isMajor || isMidnight) {
                ctx.fillStyle = isMidnight ? '#e7ebf4' : 'rgba(231,235,244,0.68)';
                const lbl = isMidnight
                    ? `${d.getDate()}.${d.getMonth() + 1}.`
                    : (majorSec < 60
                        ? `${pad2(d.getHours())}:${pad2(d.getMinutes())}:${pad2(d.getSeconds())}`
                        : `${pad2(d.getHours())}:${pad2(d.getMinutes())}`);
                ctx.fillText(lbl, x, isCompact ? 1 : 2);
            }
        }

        // Per-camera color-coded event marker lanes (extra slim)
        const laneTop = H < 45 ? 17 : 20;
        const laneBottom = H - (H < 45 ? 3 : 5);
        const cams = state.visibleCams;
        if (cams.length > 0 && laneBottom > laneTop) {
            const totalH = laneBottom - laneTop;
            const gap = cams.length > 1 ? 1.5 : 0;
            const laneH = Math.min(2.5, Math.max(1.5, (totalH - gap * (cams.length - 1)) / cams.length));
            const usedH = cams.length * laneH + (cams.length - 1) * gap;
            const topOff = laneTop + Math.max(0, (totalH - usedH) / 2);

            for (let ci = 0; ci < cams.length; ci++) {
                const cam = cams[ci];
                const y = topOff + ci * (laneH + gap);
                const color = state.camColors.get(cam) || '#5b9dff';

                // Subtle lane track
                ctx.fillStyle = 'rgba(255, 255, 255, 0.04)';
                ctx.fillRect(0, y, W, laneH);

                const list = state.eventsByCam.get(cam);
                if (!list) continue;
                ctx.fillStyle = color;
                for (let i = 0; i < list.length; i++) {
                    const ev = list[i];
                    if (ev.endMs < startMs || ev.startMs > endMs) continue;
                    const x0 = xOf(Math.max(ev.startMs, startMs));
                    const x1 = xOf(Math.min(ev.endMs, endMs));
                    const bw = Math.max(3, x1 - x0);
                    ctx.fillRect(x0, y, bw, laneH);
                }
            }
        }

        // Fixed center playhead hairline
        const cx = Math.round(W / 2);
        const phColor = state.mode === 'live' ? '#35d392' : '#ff6b76';
        ctx.fillStyle = phColor;
        ctx.fillRect(cx - 1, 0, 2, H);
        ctx.beginPath();
        ctx.arc(cx, 3, 3.5, 0, Math.PI * 2);
        ctx.fill();

        ctx.restore();
    }

    function cancelFling() {
        if (state.flingRaf) {
            cancelAnimationFrame(state.flingRaf);
            state.flingRaf = 0;
        }
        state.flinging = false;
    }

    function beginScrub() {
        cancelFling();
        state.dragging = true;
        clearTimeout(scrub.handoffTimer);
        scrub.handoffTimer = 0;
        clearTimeout(state.ovTimer);
        notifyOverlayActivity();

        if (state.mode === 'live') {
            state.centerMs = Date.now();
        }
        scrub.active = true;
        // Pause playback videos while dragging
        document.querySelectorAll('.m-pb-video').forEach(v => {
            try { if (!v.paused) v.pause(); } catch { }
        });
        document.querySelectorAll('.m-tile').forEach(t => {
            if (t._mHandoffCleanup) t._mHandoffCleanup();
            const pv = t.querySelector('.m-pb-video');
            if (pv) { delete pv._mSeekAt; delete pv._mLastOff; }
        });
    }

    function startFling(vxPxPerMs, widthPx) {
        cancelFling();
        if (!widthPx || widthPx <= 0 || Math.abs(vxPxPerMs) < FLING_MIN_VX) {
            endScrub();
            return;
        }
        let vx = Math.max(-FLING_MAX_VX, Math.min(FLING_MAX_VX, vxPxPerMs));
        state.dragging = false;
        state.flinging = true;
        scrub.active = true;
        let lastAt = performance.now();

        const step = (now) => {
            if (!state.flinging) return;
            const dt = Math.min(50, Math.max(1, now - lastAt));
            lastAt = now;

            const decay = Math.exp(-dt / FLING_TAU_MS);
            const nextVx = vx * decay;
            const avgVx = (vx + nextVx) * 0.5;
            vx = nextVx;

            const dx = avgVx * dt;
            const deltaMs = -(dx / widthPx) * state.spanSec * 1000;
            const nowMs = Date.now();
            moveScrub(deltaMs);

            const hitLive = deltaMs > 0 && state.centerMs >= nowMs - 50;
            if (hitLive || Math.abs(vx) < FLING_STOP_VX) {
                state.flingRaf = 0;
                state.flinging = false;
                endScrub();
                return;
            }
            state.flingRaf = requestAnimationFrame(step);
        };

        state.flingRaf = requestAnimationFrame(step);
    }

    function moveScrub(deltaMs) {
        const nowMs = Date.now();
        state.centerMs = Math.min(nowMs, state.centerMs + deltaMs);

        if (state.mode === 'live' && nowMs - state.centerMs > 3000) {
            state.mode = 'playback';
            const root = document.querySelector('.m-root');
            if (root) root.classList.add('mode-playback');
            if (state.dotnetRef)
                state.dotnetRef.invokeMethodAsync('OnModeChanged', 'playback', state.centerMs).catch(() => { });
        }

        if (state.mode === 'playback') {
            const dateStr = localDateKey(state.centerMs);
            const sec = localSecOfDay(state.centerMs);
            scrub.sendAll(dateStr, sec, false);
        }

        updateClockDisplays();
        updateActiveEventBadges();
        checkNeededDays();
        drawTimeline();
    }

    function endScrub() {
        cancelFling();
        state.dragging = false;
        scrub.active = false;
        hideScrubDelta();
        notifyOverlayActivity();

        const nowMs = Date.now();
        if (state.mode === 'playback' && nowMs - state.centerMs <= 2500) {
            // Dragged all the way back to "now": return to LIVE
            window.neolinkMobile.goLive();
            return;
        }
        if (state.mode === 'playback') {
            if (state.paused) setPaused(false);
            const dateStr = localDateKey(state.centerMs);
            const sec = localSecOfDay(state.centerMs);
            scrub.sendAll(dateStr, sec, true);
            const commitMs = state.centerMs;
            clearTimeout(scrub.handoffTimer);
            scrub.handoffTimer = setTimeout(() => {
                scrub.handoffTimer = 0;
                if (state.dotnetRef)
                    state.dotnetRef.invokeMethodAsync('OnScrubCommit', commitMs).catch(() => { });
            }, 120);
        } else {
            // Tiny tap without crossing 3s threshold: clean scrub state
            document.querySelectorAll('.m-tile.m-scrub-active, .m-tile.m-scrub-mse-active, .m-tile.m-scrub-gap').forEach(t => scrub.clearTileHandoff(t));
        }
        drawTimeline();
    }

    function bindTimeline() {
        if (state.tlCleanup) { state.tlCleanup(); state.tlCleanup = null; }
        const cv = document.getElementById('m-tl-canvas');
        if (!cv) return;
        state.tlCanvas = cv;

        let activePtr = null;
        let lastX = 0;
        let samples = [];

        const recordSample = (t, x) => {
            samples.push({ t, x });
            const cutoff = t - FLING_SAMPLE_WINDOW_MS;
            while (samples.length > 2 && samples[0].t < cutoff) samples.shift();
        };

        const computeVelocity = (now) => {
            if (samples.length < 2) return 0;
            const last = samples[samples.length - 1];
            if (now - last.t > FLING_MAX_IDLE_MS) return 0;
            const cutoff = now - FLING_SAMPLE_WINDOW_MS;
            let first = samples[0];
            for (let i = 0; i < samples.length - 1; i++) {
                if (samples[i].t >= cutoff) { first = samples[i]; break; }
            }
            const dt = last.t - first.t;
            if (dt < 8 || Math.abs(last.x - first.x) < FLING_MIN_DIST_PX) return 0;
            return (last.x - first.x) / dt;
        };

        const onDown = (e) => {
            if (e.button !== 0 && e.pointerType === 'mouse') return;
            e.preventDefault();
            tryEnterFullscreen();
            activePtr = e.pointerId;
            lastX = e.clientX;
            samples = [{ t: performance.now(), x: e.clientX }];
            try { cv.setPointerCapture(e.pointerId); } catch { }
            beginScrub();
        };

        const onMove = (e) => {
            if (activePtr !== e.pointerId) return;
            const rect = cv.getBoundingClientRect();
            if (rect.width <= 0) return;
            const dx = e.clientX - lastX;
            lastX = e.clientX;
            recordSample(performance.now(), e.clientX);
            moveScrub(-(dx / rect.width) * state.spanSec * 1000);
        };

        const onUp = (e) => {
            if (activePtr !== e.pointerId) return;
            activePtr = null;
            const rect = cv.getBoundingClientRect();
            const vx = computeVelocity(performance.now());
            samples = [];
            if (Math.abs(vx) >= FLING_MIN_VX && rect.width > 0) {
                startFling(vx, rect.width);
            } else {
                endScrub();
            }
        };

        const onCancel = (e) => {
            if (activePtr !== e.pointerId) return;
            activePtr = null;
            samples = [];
            endScrub();
        };

        cv.addEventListener('pointerdown', onDown);
        cv.addEventListener('pointermove', onMove);
        cv.addEventListener('pointerup', onUp);
        cv.addEventListener('pointercancel', onCancel);

        const onResize = () => drawTimeline();
        window.addEventListener('resize', onResize);

        state.tlCleanup = () => {
            cancelFling();
            cv.removeEventListener('pointerdown', onDown);
            cv.removeEventListener('pointermove', onMove);
            cv.removeEventListener('pointerup', onUp);
            cv.removeEventListener('pointercancel', onCancel);
            window.removeEventListener('resize', onResize);
        };
        drawTimeline();
    }

    // ---- One-finger double-tap-drag zoom + pan + pinch + single-tap overlay toggle ----
    function applyTileTransform(tile, zst) {
        const layers = tile.querySelectorAll('.m-live-video, .m-pb-video, .m-scrub-canvas, .m-scrub-video');
        zst.z = Math.min(6, Math.max(1, zst.z));
        if (zst.z <= 1.02) {
            zst.z = 1;
            zst.tx = 0;
            zst.ty = 0;
            tile.classList.remove('m-zoomed');
            layers.forEach(el => { el.style.transform = ''; });
        } else {
            const w = tile.clientWidth || 1;
            const h = tile.clientHeight || 1;
            zst.tx = Math.min(0, Math.max(w * (1 - zst.z), zst.tx));
            zst.ty = Math.min(0, Math.max(h * (1 - zst.z), zst.ty));
            tile.classList.add('m-zoomed');
            const tf = `translate(${zst.tx}px, ${zst.ty}px) scale(${zst.z})`;
            layers.forEach(el => { el.style.transform = tf; });
        }
        const badge = tile.querySelector('.m-zoom-badge');
        if (badge) badge.textContent = `${zst.z.toFixed(1)}×`;

        const wantMain = zst.z > 1.05;
        if (wantMain !== zst.mainActive) {
            zst.mainActive = wantMain;
            const cam = tile.dataset.cam;
            if (cam && state.dotnetRef) {
                state.dotnetRef.invokeMethodAsync('OnCamZoomChanged', cam, wantMain).catch(() => { });
            }
        }
    }

    function zoomTileAt(tile, zst, newZ, px, py) {
        const z0 = zst.z;
        const clamped = Math.min(6, Math.max(1, newZ));
        const k = clamped / z0;
        zst.tx = px - k * (px - zst.tx);
        zst.ty = py - k * (py - zst.ty);
        zst.z = clamped;
        applyTileTransform(tile, zst);
    }

    function bindTiles() {
        for (const fn of state.tileCleanups) fn();
        state.tileCleanups = [];

        document.querySelectorAll('.m-tile').forEach(tile => {
            if (!state.camZooms.has(tile))
                state.camZooms.set(tile, { z: 1, tx: 0, ty: 0, mainActive: false });
            const zst = state.camZooms.get(tile);
            bindVideoDiagnostics(tile);

            const onCtrlClick = (ev) => {
                const btn = ev.target instanceof Element ? ev.target.closest('[data-m-act]') : null;
                if (!btn) return;
                ev.stopPropagation();
                ev.preventDefault();
                const act = btn.getAttribute('data-m-act');
                if (act === 'back10') { bumpTileCtrl(tile); jumpRelativeSeconds(tile, -10); }
                else if (act === 'fwd10') { bumpTileCtrl(tile); jumpRelativeSeconds(tile, 10); }
                else if (act === 'prevEv') { bumpTileCtrl(tile); jumpRelativeEvent(tile, -1); }
                else if (act === 'nextEv') { bumpTileCtrl(tile); jumpRelativeEvent(tile, 1); }
                else if (act === 'playpause') { togglePause(tile); }
            };
            tile.addEventListener('click', onCtrlClick);

            let lastTapAt = 0;
            let lastTapX = 0;
            let lastTapY = 0;
            let dtapTimer = 0;
            let gesture = null; // { mode: 'dtap-zoom' | 'pan' | 'tap-wait' | 'tile-scrub' | 'scroll', startX, startY, lastX, lastY, baseZ, anchorX, anchorY, moved }
            const pts = new Map();
            let pinchDist = null;

            const onDown = (e) => {
                if (e.target instanceof Element && e.target.closest('button')) return;
                pts.set(e.pointerId, { x: e.clientX, y: e.clientY });
                if (pts.size === 2) {
                    if (gesture && gesture.mode === 'tile-scrub') endScrub();
                    const [a, b] = [...pts.values()];
                    pinchDist = Math.hypot(a.x - b.x, a.y - b.y);
                    gesture = null;
                    clearTimeout(dtapTimer);
                    try { tile.setPointerCapture(e.pointerId); } catch { }
                    return;
                }
                if (e.button !== 0 && e.pointerType === 'mouse') return;

                const now = performance.now();
                const rect = tile.getBoundingClientRect();
                const lx = e.clientX - rect.left;
                const ly = e.clientY - rect.top;
                const nearPrev = (now - lastTapAt < 340) && Math.hypot(e.clientX - lastTapX, e.clientY - lastTapY) < 42;

                if (nearPrev) {
                    clearTimeout(dtapTimer);
                    lastTapAt = 0;
                    gesture = {
                        mode: 'dtap-zoom',
                        ptr: e.pointerId,
                        startX: e.clientX,
                        startY: e.clientY,
                        baseZ: zst.z,
                        anchorX: lx,
                        anchorY: ly,
                        moved: false,
                    };
                    try { tile.setPointerCapture(e.pointerId); } catch { }
                    e.preventDefault();
                } else {
                    gesture = {
                        mode: zst.z > 1.02 ? 'pan' : 'tap-wait',
                        ptr: e.pointerId,
                        startX: e.clientX,
                        startY: e.clientY,
                        lastX: e.clientX,
                        lastY: e.clientY,
                        moved: false,
                    };
                    if (zst.z > 1.02) {
                        try { tile.setPointerCapture(e.pointerId); } catch { }
                    }
                }
            };

            const onMove = (e) => {
                if (pts.has(e.pointerId)) pts.set(e.pointerId, { x: e.clientX, y: e.clientY });
                if (pts.size === 2) {
                    const [a, b] = [...pts.values()];
                    const d = Math.hypot(a.x - b.x, a.y - b.y);
                    if (pinchDist && d > 10) {
                        const rect = tile.getBoundingClientRect();
                        zoomTileAt(tile, zst, zst.z * (d / pinchDist), (a.x + b.x) / 2 - rect.left, (a.y + b.y) / 2 - rect.top);
                    }
                    pinchDist = d;
                    return;
                }
                if (!gesture || gesture.ptr !== e.pointerId) return;

                if (gesture.mode === 'dtap-zoom') {
                    const dy = gesture.startY - e.clientY; // drag UP = positive = zoom IN, drag DOWN = zoom OUT
                    if (Math.abs(dy) > 6) gesture.moved = true;
                    if (gesture.moved) {
                        const factor = Math.pow(2, dy / 110);
                        zoomTileAt(tile, zst, gesture.baseZ * factor, gesture.anchorX, gesture.anchorY);
                    }
                    e.preventDefault();
                } else if (gesture.mode === 'pan') {
                    const dx = e.clientX - gesture.lastX;
                    const dy = e.clientY - gesture.lastY;
                    gesture.lastX = e.clientX;
                    gesture.lastY = e.clientY;
                    if (Math.hypot(e.clientX - gesture.startX, e.clientY - gesture.startY) > 4)
                        gesture.moved = true;
                    zst.tx += dx;
                    zst.ty += dy;
                    applyTileTransform(tile, zst);
                    e.preventDefault();
                } else if (gesture.mode === 'tile-scrub') {
                    const rect = tile.getBoundingClientRect();
                    if (rect.width > 0) {
                        const dx = e.clientX - gesture.lastX;
                        gesture.lastX = e.clientX;
                        // Match bottom timeline ruler direction: drag RIGHT = past, drag LEFT = future
                        moveScrub(-(dx / rect.width) * FINE_SCRUB_SPAN_SEC * 1000);
                        showScrubDelta(tile, state.centerMs - (gesture.baseCenterMs ?? state.centerMs), 0);
                    }
                    e.preventDefault();
                } else if (gesture.mode === 'tap-wait') {
                    const dxTotal = e.clientX - gesture.startX;
                    const dyTotal = e.clientY - gesture.startY;
                    if (Math.hypot(dxTotal, dyTotal) > 10) {
                        gesture.moved = true;
                        if (Math.abs(dxTotal) > Math.abs(dyTotal) * 1.2) {
                            gesture.mode = 'tile-scrub';
                            gesture.baseCenterMs = state.mode === 'live' ? Date.now() : state.centerMs;
                            try { tile.setPointerCapture(e.pointerId); } catch { }
                            beginScrub();
                            const rect = tile.getBoundingClientRect();
                            if (rect.width > 0) {
                                const dx = e.clientX - gesture.lastX;
                                gesture.lastX = e.clientX;
                                moveScrub(-(dx / rect.width) * FINE_SCRUB_SPAN_SEC * 1000);
                                showScrubDelta(tile, state.centerMs - gesture.baseCenterMs, 0);
                            }
                            e.preventDefault();
                        } else {
                            gesture.mode = 'scroll';
                        }
                    }
                }
            };

            const onUp = (e) => {
                pts.delete(e.pointerId);
                if (pts.size < 2) pinchDist = null;
                if (!gesture || gesture.ptr !== e.pointerId) return;

                const g = gesture;
                gesture = null;

                if (state.isLandscape) tryEnterFullscreen();

                if (g.mode === 'tile-scrub') {
                    endScrub();
                } else if (g.mode === 'dtap-zoom') {
                    if (!g.moved) {
                        // Quick double-tap in thirds: left = -10s, middle = toggle zoom (2.0x / reset), right = +10s
                        const rect = tile.getBoundingClientRect();
                        const frac = rect.width > 0 ? g.anchorX / rect.width : 0.5;
                        if (frac < 1 / 3) jumpRelativeSeconds(tile, -10);
                        else if (frac > 2 / 3) jumpRelativeSeconds(tile, 10);
                        else if (zst.z > 1.05) { zst.z = 1; applyTileTransform(tile, zst); }
                        else zoomTileAt(tile, zst, 2.0, g.anchorX, g.anchorY);
                    }
                } else if ((g.mode === 'tap-wait' || g.mode === 'pan') && !g.moved) {
                    const now = performance.now();
                    lastTapAt = now;
                    lastTapX = e.clientX;
                    lastTapY = e.clientY;
                    if (state.isLandscape) {
                        clearTimeout(dtapTimer);
                        dtapTimer = setTimeout(() => toggleOverlay(), 260);
                    } else {
                        clearTimeout(dtapTimer);
                        dtapTimer = setTimeout(() => toggleTileCtrl(tile), 260);
                    }
                }
            };

            const onCancel = (e) => {
                pts.delete(e.pointerId);
                if (pts.size < 2) pinchDist = null;
                if (gesture && gesture.ptr === e.pointerId) {
                    const g = gesture;
                    gesture = null;
                    if (g.mode === 'tile-scrub') endScrub();
                }
            };

            const onTouchStart = (e) => {
                if (e.touches.length >= 2) e.preventDefault();
            };

            const onTouchMove = (e) => {
                if (e.touches.length >= 2 || (gesture && (gesture.mode === 'tile-scrub' || gesture.mode === 'pan' || gesture.mode === 'dtap-zoom')))
                    e.preventDefault();
            };

            const onTouchEnd = () => {
                if (state.isLandscape) tryEnterFullscreen(false);
            };

            tile.addEventListener('pointerdown', onDown);
            tile.addEventListener('pointermove', onMove);
            tile.addEventListener('pointerup', onUp);
            tile.addEventListener('pointercancel', onCancel);
            tile.addEventListener('touchstart', onTouchStart, { passive: false });
            tile.addEventListener('touchmove', onTouchMove, { passive: false });
            tile.addEventListener('touchend', onTouchEnd);

            state.tileCleanups.push(() => {
                clearTimeout(dtapTimer);
                clearTimeout(tile._mCtrlTimer);
                tile.removeEventListener('click', onCtrlClick);
                tile.removeEventListener('pointerdown', onDown);
                tile.removeEventListener('pointermove', onMove);
                tile.removeEventListener('pointerup', onUp);
                tile.removeEventListener('pointercancel', onCancel);
                tile.removeEventListener('touchstart', onTouchStart);
                tile.removeEventListener('touchmove', onTouchMove);
                tile.removeEventListener('touchend', onTouchEnd);
            });
        });
    }

    // ---- Seek-storm-free playback sync (same proven rules as neolink.js) ----
    function syncPlaybackVideo(videoId, url, offset, playing, rate, muted, live) {
        const v = document.getElementById(videoId);
        if (!v) return 0;
        if (scrub.active || scrub.handoffTimer) return 0;
        const tile = v.closest('.m-tile');
        const clearMeta = () => {
            if (v._mMetaFn) { v.removeEventListener('loadedmetadata', v._mMetaFn); v._mMetaFn = null; }
        };
        const busy = (b) => { if (tile) tile.classList.toggle('m-loading', b); };

        if (!v.dataset.mBusyHook) {
            v.dataset.mBusyHook = '1';
            const settle = () => {
                const t2 = v.closest('.m-tile');
                if (!t2) return;
                const hasFrame = !!v.dataset.mUrl && !v.error && v.readyState >= 2 && v.videoWidth > 0;
                t2.classList.toggle('m-has-pb', hasFrame);
                t2.classList.toggle('m-loading', !!v.dataset.mUrl && !v.error && (v.seeking || v.readyState < 2));
            };
            for (const ev of ['seeking', 'waiting', 'seeked', 'canplay', 'playing', 'loadeddata'])
                v.addEventListener(ev, settle);
        }

        v.muted = muted !== false;
        if (!v.muted && v.volume !== 1) v.volume = 1;

        if (!url) {
            busy(false);
            if (tile) tile.classList.remove('m-has-pb');
            scrub.clearTileHandoff(tile);
            clearMeta();
            delete v._mTarget;
            delete v._mSeekAt;
            delete v._mLastOff;
            delete v._mReloadAt;
            delete v.dataset.mUrl;
            if (v.getAttribute('src')) { v.removeAttribute('src'); try { v.load(); } catch { } }
            return 0;
        }

        const r = Math.max(0.25, Math.min(4, rate || 1));
        const attachSrc = (srcUrl) => {
            const onMeta = () => {
                clearMeta();
                if (!Number.isFinite(v._mTarget)) return;
                const d = Number.isFinite(v.duration) && v.duration > 0 ? v.duration : v._mTarget;
                const tgt = Math.min(v._mTarget, Math.max(0, d - 0.1));
                if (Math.abs((v.currentTime || 0) - tgt) > 0.25) {
                    try { v._mSeekAt = performance.now(); v.currentTime = tgt; } catch { }
                }
            };
            clearMeta();
            v._mTarget = offset;
            v._mSeekAt = performance.now();
            v._mLastOff = offset;
            v._mMetaFn = onMeta;
            v.addEventListener('loadedmetadata', onMeta);
            v.src = srcUrl;
            try { v.load(); } catch { }
            try { v.currentTime = offset; } catch { }
        };

        const dur = v.dataset.mUrl === url ? v.duration : NaN;
        const pastEnd = Number.isFinite(dur) && dur > 0 && offset >= dur - 0.3;
        let reloadingLive = false;
        if (v.dataset.mUrl !== url) {
            v.dataset.mUrl = url;
            delete v._mReloadAt;
            attachSrc(url);
        } else if (live && pastEnd && (performance.now() - (v._mReloadAt || 0) > 8000)) {
            reloadingLive = true;
            v._mReloadAt = performance.now();
            attachSrc(url + (url.includes('?') ? '&' : '?') + '_r=' + Date.now());
        } else if (!pastEnd) {
            const now = performance.now();
            const jumped = v._mLastOff != null && Math.abs(offset - v._mLastOff) > Math.max(3, r * 2);
            v._mLastOff = offset;
            if (v.readyState < 1) {
                v._mTarget = offset;
            } else {
                const tol = playing ? Math.max(1.5, r * 0.75) : 0.05;
                const inFlight = v.seeking && !jumped && (now - (v._mSeekAt || 0) < 6000);
                const recentPlaySeek = playing && !jumped && (now - (v._mSeekAt || 0) < 2500);
                if (!inFlight && !recentPlaySeek && Math.abs(v.currentTime - offset) > tol) {
                    let canSeek = true;
                    if (!jumped && v.seekable && v.seekable.length > 0) {
                        canSeek = false;
                        for (let i = 0; i < v.seekable.length; i++) {
                            if (offset >= v.seekable.start(i) - 1.0 && offset <= v.seekable.end(i) + 1.0) {
                                canSeek = true;
                                break;
                            }
                        }
                    }
                    if (canSeek) {
                        v._mTarget = offset;
                        v._mSeekAt = now;
                        v.currentTime = offset;
                    }
                }
            }
        }

        const isPastEnd = !reloadingLive && pastEnd;
        if (tile && (tile.classList.contains('m-scrub-active') || tile.classList.contains('m-scrub-mse-active')) && !scrub.active) {
            if (isPastEnd || (!v.seeking && v.readyState >= 2 && Math.abs(v.currentTime - offset) <= 1.5)) {
                scrub.clearTileHandoff(tile);
            } else if (!tile._mHandoffHooked) {
                tile._mHandoffHooked = true;
                const cleanup = () => {
                    tile._mHandoffHooked = false;
                    tile._mHandoffCleanup = null;
                    clearTimeout(tile._mHandoffTimer);
                    tile._mHandoffTimer = 0;
                    v.removeEventListener('seeked', onEv);
                    v.removeEventListener('loadeddata', onEv);
                    v.removeEventListener('error', onEv);
                };
                const onEv = (ev) => {
                    if (ev.type === 'loadeddata' && (v.seeking || Math.abs((v.currentTime || 0) - (v._mTarget ?? offset)) > 2.0))
                        return;
                    cleanup();
                    if (!scrub.active) scrub.clearTileHandoff(tile);
                };
                const onTimeout = () => {
                    cleanup();
                    if (!scrub.active) scrub.clearTileHandoff(tile);
                };
                tile._mHandoffCleanup = cleanup;
                v.addEventListener('seeked', onEv);
                v.addEventListener('loadeddata', onEv);
                v.addEventListener('error', onEv);
                clearTimeout(tile._mHandoffTimer);
                tile._mHandoffTimer = setTimeout(onTimeout, 6000);
            }
        }

        try {
            if (v.defaultPlaybackRate !== r) v.defaultPlaybackRate = r;
            if (v.playbackRate !== r) v.playbackRate = r;
        } catch { }
        if (playing && !isPastEnd) { if (v.paused) v.play().catch(() => { }); }
        else if (!v.paused) v.pause();
        if (v.error) { busy(false); return -1; }
        if (isPastEnd) { busy(false); return 0; }
        busy(v.seeking || v.readyState < 2);
        return playing ? Math.max(0, offset - (v.currentTime || 0)) : 0;
    }

    // ---- Public API called by Mobile.razor ----
    window.neolinkMobile = {
        init(dotnetRef) {
            this.dispose();
            state.dotnetRef = dotnetRef;
            state.initialized = true;
            state.mode = 'live';
            state.spanSec = 1800;
            state.centerMs = Date.now();
            state.requestedDays.clear();
            state.lastActiveEvJson = '';

            state.mq = window.matchMedia(LANDSCAPE_MQ);
            const syncOrient = () => {
                const land = !!state.mq.matches;
                if (land !== state.isLandscape || !state._orientSent) {
                    state._orientSent = true;
                    state.isLandscape = land;
                    if (land) {
                        notifyOverlayActivity();
                        tryEnterFullscreen(false);
                    } else {
                        clearTimeout(state.ovTimer);
                        state.ovShown = true;
                        document.querySelector('.m-root')?.classList.add('m-ov-show');
                        tryExitFullscreen();
                    }
                    state.dotnetRef?.invokeMethodAsync('OnOrientationChanged', land).catch(() => { });
                    setTimeout(() => drawTimeline(), 60);
                }
            };
            state.mqHandler = syncOrient;
            if (state.mq.addEventListener) state.mq.addEventListener('change', syncOrient);
            window.addEventListener('orientationchange', syncOrient);
            const onRootClick = (ev) => {
                if (!state.isLandscape) return;
                const isFsBtn = ev.target instanceof Element && ev.target.closest('#m-fs-btn');
                if (isFsBtn) {
                    ev.stopPropagation();
                    if (document.fullscreenElement || document.webkitFullscreenElement) tryExitFullscreen();
                    else tryEnterFullscreen(true);
                    return;
                }
                tryEnterFullscreen(false);
            };
            state.fsClickHandler = onRootClick;
            document.addEventListener('click', onRootClick, true);
            document.addEventListener('fullscreenchange', syncFsClass);
            document.addEventListener('webkitfullscreenchange', syncFsClass);
            syncFsClass();
            syncOrient();

            const onTouchStopFling = (ev) => {
                if (!state.flinging) return;
                if (ev.target instanceof Element && ev.target.closest('#m-tl-canvas')) return;
                endScrub();
            };
            state.flingStopHandler = onTouchStopFling;
            document.addEventListener('pointerdown', onTouchStopFling, true);

            bindTimeline();
            bindTiles();
            updateClockDisplays();
            checkNeededDays();

            state.clockTimer = setInterval(() => {
                if (state.dragging || state.flinging) return;
                if (state.mode === 'live') {
                    state.centerMs = Date.now();
                } else if (!scrub.handoffTimer && !state.paused) {
                    // Advance local playback clock smoothly between Blazor sync ticks
                    state.centerMs = Math.min(Date.now(), state.centerMs + 500);
                    if (Date.now() - state.centerMs < 1500) {
                        this.goLive();
                        return;
                    }
                }
                updateClockDisplays();
                updateActiveEventBadges();
                drawTimeline();
            }, 500);
        },

        rebindTiles() {
            bindTiles();
            drawTimeline();
        },

        setContext(ctx) {
            if (!ctx) return;
            scrub.server = ctx.server || '';
            scrub.token = ctx.token || '';
            scrub.cameras = ctx.cameras || [];
            scrub.camMap.clear();
            state.visibleCams = [];
            state.camColors.clear();
            for (const c of scrub.cameras) {
                scrub.camMap.set(c.name, c);
                state.visibleCams.push(c.name);
                if (c.color) state.camColors.set(c.name, c.color);
            }
            drawTimeline();
            updateActiveEventBadges();
            scrub.prefetchDay(localDateKey(Date.now()));
        },

        setEvents(eventsByCam) {
            state.eventsByCam.clear();
            if (eventsByCam) {
                for (const [cam, list] of Object.entries(eventsByCam)) {
                    state.eventsByCam.set(cam, (list || []).sort((a, b) => a.startMs - b.startMs));
                }
            }
            drawTimeline();
            updateActiveEventBadges();
            scrub.prefetchDay(localDateKey(Date.now()));
        },

        setMode(mode, centerMs) {
            cancelFling();
            state.mode = mode === 'playback' ? 'playback' : 'live';
            if (Number.isFinite(centerMs)) state.centerMs = centerMs;
            const root = document.querySelector('.m-root');
            if (root) root.classList.toggle('mode-playback', state.mode === 'playback');
            if (state.mode === 'live') {
                state.paused = false;
                if (root) root.classList.remove('m-paused');
                state.centerMs = Date.now();
                scrub.active = false;
                clearTimeout(scrub.handoffTimer);
                scrub.handoffTimer = 0;
                document.querySelectorAll('.m-tile.m-scrub-active, .m-tile.m-scrub-mse-active, .m-tile.m-scrub-gap').forEach(t => scrub.clearTileHandoff(t));
                document.querySelectorAll('.m-tile.m-has-pb').forEach(t => t.classList.remove('m-has-pb'));
            }
            updateClockDisplays();
            updateActiveEventBadges();
            drawTimeline();
        },

        goLive() {
            this.setMode('live', Date.now());
            if (state.dotnetRef)
                state.dotnetRef.invokeMethodAsync('OnModeChanged', 'live', Date.now()).catch(() => { });
        },

        zoomTimeline(dir) {
            if (state.flinging) {
                cancelFling();
                endScrub();
            }
            // dir < 0 => zoom IN (smaller span), dir > 0 => zoom OUT (larger span)
            let idx = SPANS.indexOf(state.spanSec);
            if (idx < 0) idx = 1;
            idx = Math.max(0, Math.min(SPANS.length - 1, idx + (dir > 0 ? 1 : -1)));
            state.spanSec = SPANS[idx];
            setText('m-tl-span', SPAN_LABELS[state.spanSec] || `${Math.round(state.spanSec / 60)} min`);
            notifyOverlayActivity();
            checkNeededDays();
            drawTimeline();
        },

        getCenterMs() {
            return state.mode === 'live' ? Date.now() : state.centerMs;
        },

        syncPlaybackAll(entries) {
            let maxLag = 0;
            for (const e of entries || []) {
                const lag = syncPlaybackVideo(e.id, e.url, e.offset, e.playing, e.rate, e.muted, e.live);
                if (lag > maxLag) maxLag = lag;
            }
            return maxLag;
        },

        resetAllZooms() {
            document.querySelectorAll('.m-tile').forEach(tile => {
                const zst = state.camZooms.get(tile);
                if (zst && zst.z !== 1) {
                    zst.z = 1;
                    applyTileTransform(tile, zst);
                }
            });
        },

        setMuted(videoId, muted) {
            const v = document.getElementById(videoId);
            if (!v) return;
            v.muted = muted !== false;
            if (!v.muted && v.volume !== 1) v.volume = 1;
        },

        wakeOverlay() {
            notifyOverlayActivity();
        },

        dispose() {
            cancelFling();
            clearInterval(state.clockTimer);
            state.clockTimer = 0;
            clearTimeout(state.ovTimer);
            state.ovTimer = 0;
            if (state.tlCleanup) { state.tlCleanup(); state.tlCleanup = null; }
            for (const fn of state.tileCleanups) fn();
            state.tileCleanups = [];
            if (state.mq && state.mqHandler) {
                if (state.mq.removeEventListener) state.mq.removeEventListener('change', state.mqHandler);
                window.removeEventListener('orientationchange', state.mqHandler);
            }
            if (state.flingStopHandler) {
                document.removeEventListener('pointerdown', state.flingStopHandler, true);
                state.flingStopHandler = null;
            }
            if (state.fsClickHandler) {
                document.removeEventListener('click', state.fsClickHandler, true);
                state.fsClickHandler = null;
            }
            document.removeEventListener('fullscreenchange', syncFsClass);
            document.removeEventListener('webkitfullscreenchange', syncFsClass);
            state.mq = null;
            state.mqHandler = null;
            state._orientSent = false;
            scrub.disposeAll();
            state.dotnetRef = null;
            state.initialized = false;
        },
    };
})();
