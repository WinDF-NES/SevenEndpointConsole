/* 远程桌面页 · 云电脑风格控制器（触摸板 / 直接触屏 / 缩放 / 特殊键 / 滚轮条） */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;

  var Q = new URLSearchParams(location.search);
  var RDP = {
    watching: false, device: "", ws: null, timer: null, fps: 0, frames: 0, fpsAt: 0,
    inFlight: false, latestBlob: null, reconnectN: 0, native: false,
    waitTimer: null, gotFrame: false,
    vcodec: "", vwidth: 0, vheight: 0, decoder: null, decReady: false,
    decNeedKey: true, decTs: 0, decCodec: "", decW: 0, decH: 0, decFps: 24,
    mode: "touchpad", view: { zoom: 1, panX: 0, panY: 0 }, ptr: { x: .5, y: .5 },
    moveAt: 0, moveTimer: null, pending: null, isTouch: false, res: "",
    reqCode: Q.get("code") || "", reqDev: Q.get("device") || "", extMembers: null, extTried: false,
    fromAdmin: Q.get("admin") === "1",
    alive: false, autoTimer: null, hintTimer: null
  };
  function apiCode() { return RDP.reqCode || (SE.space ? SE.space.code : ""); }
  function isForeign() { return !!RDP.reqCode && !!SE.space && RDP.reqCode !== SE.space.code; }

  function renderRdp() {
    var ms = (isForeign() ? (RDP.extMembers || []) : (SE.mine && SE.mine.members) || []);
    var sel = $("rdpDevice"), old = RDP.device || sel.value;
    sel.innerHTML = ms.length ? ms.map(function (m) {
      return '<option value="' + esc(m.deviceId) + '">' + esc(m.deviceName) + (m.viewing ? t("rdp.live") : "") + "</option>";
    }).join("") : '<option value="">' + t("rdp.none") + "</option>";
    if (RDP.reqDev && ms.some(function (m) { return m.deviceId === RDP.reqDev; })) sel.value = RDP.reqDev;
    else if (old && ms.some(function (m) { return m.deviceId === old; })) sel.value = old;
    updateRdpUi();
  }

  function updateRdpUi() {
    var bw = $("btnWatch");
    if (bw) { bw.textContent = RDP.watching ? t("rdp.stop") : t("rdp.watch"); bw.classList.toggle("danger", RDP.watching); }
    var st = $("rdpStatus");
    if (st) st.textContent = RDP.watching ? t("rdp.fps", { d: RDP.device.slice(0, 8), f: RDP.fps }) : t("rdp.na");
    var stage = $("rdpStage");
    if (stage) stage.classList.toggle("live", RDP.watching && $("rdpControl").checked);
    ["rdpTools", "rdpKeys", "rdpScroll"].forEach(function (id) { var e = $(id); if (e) e.hidden = !RDP.watching; });
    var s = $("rdpStats"); if (s) s.hidden = !RDP.watching;
    var tp = $("rdpModeTp"), dr = $("rdpModeDir");
    if (tp) tp.classList.toggle("active", RDP.mode === "touchpad");
    if (dr) dr.classList.toggle("active", RDP.mode === "direct");
    if ($("statFps")) $("statFps").textContent = RDP.fps || 0;
    var nat = $("rdpNative"); if (nat) nat.classList.toggle("active", RDP.native);
    paintCursor();
  }

  function startWatch() {
    // 页面已被切走（原地换页）后，延迟的自动开播不能再碰已经不存在的元素
    if (!RDP.alive || !$("rdpDevice")) return;
    if (!apiCode()) { SE.toast(t("msg.selTeam"), "err"); return; }
    var dev = $("rdpDevice").value;
    if (!dev) { SE.toast(t("rdp.none"), "err"); return; }
    RDP.watching = true; RDP.device = dev; RDP.frames = 0; RDP.fpsAt = Date.now(); RDP.reconnectN = 0;
    RDP.gotFrame = false; clearTimeout(RDP.waitTimer);
    RDP.latestBlob = null; RDP.inFlight = false;
    RDP.vcodec = ""; closeDecoder();
    var cv = $("rdpCanvas"); if (cv) { cv.hidden = true; }
    $("rdpEmpty").hidden = true; $("rdpStage").classList.add("live");
    resetView(); RDP.ptr = { x: .5, y: .5 };
    updateRdpUi(); connectStream();
  }

  function stopWatch() {
    RDP.watching = false; clearTimeout(RDP.timer); RDP.timer = null;
    clearTimeout(RDP.waitTimer); RDP.waitTimer = null;
    if (RDP.ws) { try { RDP.ws.close(); } catch (e) { } RDP.ws = null; }
    RDP.latestBlob = null; RDP.inFlight = false;
    closeDecoder();
    var cv = $("rdpCanvas"); if (cv) { cv.hidden = true; var ctx = cv.getContext("2d"); ctx.clearRect(0, 0, cv.width, cv.height); }
    $("rdpEmpty").hidden = false; $("rdpStage").classList.remove("live");
    resetView(); updateRdpUi();
  }

  function streamUrl() {
    var base = new URL(SE.apiBase(), location.href);
    var proto = base.protocol === "https:" ? "wss:" : "ws:";
    return proto + "//" + base.host + "/api/teams/" + encodeURIComponent(apiCode()) +
      "/ws/" + encodeURIComponent(RDP.device);
  }

  function connectStream() {
    if (!RDP.watching) return;
    if (RDP.ws) { try { RDP.ws.close(); } catch (e) { } RDP.ws = null; }
    var ws;
    try { ws = new WebSocket(streamUrl()); ws.binaryType = "arraybuffer"; }
    catch (e) { scheduleReconnect(); return; }
    RDP.ws = ws;
    ws.onopen = function () {
      RDP.reconnectN = 0;
      if ($("rdpStatus")) $("rdpStatus").textContent = "实时连接已建立，等待设备推流…";
      clearTimeout(RDP.waitTimer);
      RDP.waitTimer = setTimeout(function () {
        if (RDP.watching && !RDP.gotFrame && $("rdpStatus"))
          $("rdpStatus").textContent = "已连接，但设备未推流：请确认客户端在线并允许远程画面";
      }, 6000);
    };
    ws.onmessage = function (ev) {
      if (typeof ev.data === "string") { handleStreamMsg(ev.data); return; }
      if (RDP.vcodec === "h264") { handleH264(ev.data); return; }
      if (ev.data && (ev.data.byteLength || ev.data.size)) queueFrame(ev.data);
    };
    ws.onerror = function () { };
    ws.onclose = function (ev) {
      clearTimeout(RDP.waitTimer);
      if (!RDP.watching) return;
      // 4003：服务端复核时发现授权已被撤销（分享被删、被管理员终止），重连没有意义
      if (ev && ev.code === 4003) {
        stopWatch();
        SE.toast("观看授权已被撤销，远程画面已断开", "err");
        return;
      }
      scheduleReconnect();
    };
  }

  function scheduleReconnect() {
    clearTimeout(RDP.timer); RDP.timer = null;
    if (!RDP.watching) return;
    RDP.reconnectN++;
    if (RDP.reconnectN > 12) { stopWatch(); SE.toast("实时画面连接失败，请稍后重试", "err"); return; }
    if ($("rdpStatus")) $("rdpStatus").textContent = "连接中断，正在重连…";
    RDP.timer = setTimeout(connectStream, 1000);
  }

  function handleStreamMsg(raw) {
    var m;
    try { m = JSON.parse(raw); } catch (e) { return; }
    if (!m) return;
    if (m.error) { SE.toast(m.error, "err"); return; }
    if (m.type === "codec" || m.type === "stream") {
      var codec = String(m.codec || "");
      if (/^avc1\./i.test(codec) || /^h264/i.test(codec)) {
        RDP.vcodec = "h264";
        RDP.vwidth = +m.width || 0;
        RDP.vheight = +m.height || 0;
        RDP.decFps = +m.fps || RDP.decFps || 24;
        initDecoder(codec, RDP.vwidth, RDP.vheight);
      } else if (codec === "jpeg") {
        RDP.vcodec = "jpeg";
        closeDecoder();
      }
    }
  }

  function closeDecoder() {
    if (RDP.decoder) { try { RDP.decoder.close(); } catch (e) { } }
    RDP.decoder = null; RDP.decReady = false; RDP.decNeedKey = true; RDP.decTs = 0;
  }

  function initDecoder(codec, w, h) {
    if (typeof VideoDecoder !== "function") {
      if ($("rdpStatus")) $("rdpStatus").textContent = "当前浏览器不支持 H.264 解码，请使用 Chrome / Edge";
      return;
    }
    if (RDP.decoder && RDP.decCodec === codec && RDP.decW === w && RDP.decH === h) return;
    closeDecoder();
    try {
      var dec = new VideoDecoder({
        output: function (frame) { drawVideoFrame(frame); },
        error: function (e) {
          RDP.decReady = false;
          if ($("rdpStatus")) $("rdpStatus").textContent = "H.264 解码失败：" + ((e && e.message) || "未知错误");
        }
      });
      var cfg = { codec: codec, optimizeForLatency: true };
      if (w > 0) cfg.codedWidth = w;
      if (h > 0) cfg.codedHeight = h;
      dec.configure(cfg);
      RDP.decoder = dec; RDP.decReady = true; RDP.decCodec = codec;
      RDP.decW = w; RDP.decH = h; RDP.decNeedKey = true; RDP.decTs = 0;
      if ($("rdpStatus")) $("rdpStatus").textContent = "H.264 实时画面已连接，等待关键帧…";
    } catch (e) {
      RDP.decReady = false;
      if ($("rdpStatus")) $("rdpStatus").textContent = "H.264 初始化失败：" + ((e && e.message) || e);
    }
  }

  function hasIdr(u8) {
    for (var i = 0; i < u8.length - 4; i++) {
      if (u8[i] === 0 && u8[i + 1] === 0 && u8[i + 2] === 1) {
        var t = u8[i + 3] & 31;
        if (t === 5) return true;
        i += 2;
      }
    }
    return false;
  }

  function handleH264(buf) {
    if (!RDP.watching) return;
    var u8 = (buf instanceof Uint8Array) ? buf : new Uint8Array(buf);
    if (!u8.length) return;
    var key = hasIdr(u8);
    // 解码器出错后（decReady=false）不会自己好起来：等下一个关键帧重建解码器
    if (!RDP.decoder || !RDP.decReady) {
      if (!key || !RDP.decCodec) return;
      initDecoder(RDP.decCodec, RDP.decW, RDP.decH);
      if (!RDP.decReady) return;
    }
    if (RDP.decNeedKey && !key) return;
    if (key) {
      RDP.decNeedKey = false;
      if (RDP.decoder.decodeQueueSize > 8) {
        // 解码积压时从关键帧重开，优先低延迟。必须先关掉旧解码器：
        // initDecoder 遇到相同参数会直接复用，积压的帧照样排在队列里。
        closeDecoder();
        initDecoder(RDP.decCodec, RDP.decW, RDP.decH);
        RDP.decNeedKey = false;
      }
    } else if (RDP.decoder.decodeQueueSize > 12) {
      RDP.decNeedKey = true;
      return;
    }
    RDP.decTs += Math.max(1, Math.round(1000 / (RDP.decFps || 24)));
    try {
      RDP.decoder.decode(new EncodedVideoChunk({
        type: key ? "key" : "delta",
        timestamp: RDP.decTs,
        data: u8
      }));
    } catch (e) { }
  }

  function drawVideoFrame(frame) {
    if (!RDP.watching) { frame.close(); return; }
    var cv = $("rdpCanvas");
    if (!cv) { frame.close(); return; }
    var w = frame.displayWidth || frame.codedWidth || 0;
    var h = frame.displayHeight || frame.codedHeight || 0;
    if (w < 1 || h < 1) { frame.close(); return; }
    if (cv.width !== w || cv.height !== h) {
      cv.width = w; cv.height = h;
      RDP.res = w + " × " + h;
      if ($("statRes")) $("statRes").textContent = RDP.res;
    }
    var ctx = cv.getContext("2d");
    ctx.imageSmoothingEnabled = true;
    ctx.imageSmoothingQuality = "high";
    ctx.drawImage(frame, 0, 0, w, h);
    frame.close();
    cv.hidden = false;
    markFrame();
  }

  function markFrame() {
    if (!RDP.gotFrame) {
      RDP.gotFrame = true;
      clearTimeout(RDP.waitTimer);
      if ($("rdpStatus")) $("rdpStatus").textContent = RDP.vcodec === "h264" ? "H.264 画面已接入" : "实时画面已连接";
    }
    RDP.frames++;
    var now = Date.now();
    if (now - RDP.fpsAt >= 1000) {
      RDP.fps = Math.round(RDP.frames * 1000 / (now - RDP.fpsAt));
      RDP.frames = 0; RDP.fpsAt = now;
      if ($("statFps")) $("statFps").textContent = RDP.fps;
    }
    paintCursor();
  }

  function queueFrame(buf) {
    if (!RDP.watching) return;
    var blob = (typeof Blob !== "undefined" && buf instanceof Blob) ? buf : new Blob([buf], { type: "image/jpeg" });
    RDP.latestBlob = blob;     // 只保留最新帧，解码慢时自动丢旧帧，避免越看越延迟
    pumpFrame();
  }

  function pumpFrame() {
    if (!RDP.watching || RDP.inFlight) return;
    var blob = RDP.latestBlob;
    if (!blob) return;
    RDP.latestBlob = null; RDP.inFlight = true;
    if (typeof createImageBitmap !== "function") { RDP.inFlight = false; return; }
    createImageBitmap(blob).then(function (bmp) {
      // 解码期间用户点了"停止观看"：这一帧不能再画回画布
      if (!RDP.watching) { bmp.close(); return; }
      var cv = $("rdpCanvas");
      if (!cv) { bmp.close(); return; }
      if (cv.width !== bmp.width || cv.height !== bmp.height) {
        cv.width = bmp.width; cv.height = bmp.height;
        RDP.res = bmp.width + " × " + bmp.height;
        if ($("statRes")) $("statRes").textContent = RDP.res;
      }
      var ctx = cv.getContext("2d");
      ctx.imageSmoothingEnabled = true;
      ctx.imageSmoothingQuality = "high";
      ctx.drawImage(bmp, 0, 0);
      bmp.close();
      cv.hidden = false;
      markFrame();
    }).catch(function () { }).finally(function () {
      RDP.inFlight = false;
      if (RDP.latestBlob) pumpFrame();
    });
  }

  function rdpSend(type, payload) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    SE.post("/api/teams/" + encodeURIComponent(apiCode()) + "/commands", { type: type, deviceId: RDP.device, payload: payload }).catch(function () { });
  }
  function sendMove(x, y) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    RDP.pending = { x: x, y: y };
    var now = Date.now();
    if (now - RDP.moveAt >= 70) { RDP.moveAt = now; var p = RDP.pending; RDP.pending = null; rdpSend("mouse", { action: "move", x: p.x, y: p.y }); return; }
    clearTimeout(RDP.moveTimer);
    RDP.moveTimer = setTimeout(function () { if (RDP.pending) { RDP.moveAt = Date.now(); var q = RDP.pending; RDP.pending = null; rdpSend("mouse", { action: "move", x: q.x, y: q.y }); } }, 70);
  }
  function clamp01(v) { return Math.min(1, Math.max(0, v)); }
  function rdpPoint(cx, cy) {
    var img = $("rdpCanvas"), rect = img.getBoundingClientRect();
    if (rect.width < 1 || rect.height < 1) return null;
    return { x: clamp01((cx - rect.left) / rect.width), y: clamp01((cy - rect.top) / rect.height) };
  }

  // 视图缩放
  function applyView() {
    var img = $("rdpCanvas");
    img.style.transformOrigin = "50% 50%";
    img.style.transform = "translate(" + RDP.view.panX + "px," + RDP.view.panY + "px) scale(" + RDP.view.zoom + ")";
    if ($("rdpZoomVal")) $("rdpZoomVal").textContent = Math.round(RDP.view.zoom * 100) + "%";
    paintCursor();
  }
  function clampPan() {
    var sr = $("rdpStage").getBoundingClientRect(), z = RDP.view.zoom;
    var mx = Math.max(0, (z - 1) * sr.width / 2 + 40), my = Math.max(0, (z - 1) * sr.height / 2 + 40);
    RDP.view.panX = Math.min(mx, Math.max(-mx, RDP.view.panX));
    RDP.view.panY = Math.min(my, Math.max(-my, RDP.view.panY));
  }
  function setZoomAt(z, cx, cy) {
    z = Math.min(4, Math.max(.8, z));
    var sr = $("rdpStage").getBoundingClientRect();
    var px = (cx != null ? cx : sr.left + sr.width / 2) - (sr.left + sr.width / 2);
    var py = (cy != null ? cy : sr.top + sr.height / 2) - (sr.top + sr.height / 2);
    var k = z / RDP.view.zoom;
    RDP.view.panX = px - (px - RDP.view.panX) * k;
    RDP.view.panY = py - (py - RDP.view.panY) * k;
    RDP.view.zoom = z; clampPan(); applyView();
  }
  function resetView() { RDP.view = { zoom: 1, panX: 0, panY: 0 }; applyView(); }
  function toggleZoomAt(cx, cy) { setZoomAt(RDP.view.zoom > 1.05 ? 1 : 2, cx, cy); }

  function paintCursor() {
    var c = $("rdpCursor"), img = $("rdpCanvas");
    if (!c) return;
    if (RDP.mode !== "touchpad" || !RDP.watching || !$("rdpControl").checked || img.hidden) { c.hidden = true; return; }
    var sr = $("rdpStage").getBoundingClientRect(), ir = img.getBoundingClientRect();
    if (ir.width < 1) { c.hidden = true; return; }
    c.hidden = false;
    c.style.left = (ir.left - sr.left + RDP.ptr.x * ir.width) + "px";
    c.style.top = (ir.top - sr.top + RDP.ptr.y * ir.height) + "px";
  }

  // 触摸手势
  var T = { active: false, two: false, id: null, sx: 0, sy: 0, lx: 0, ly: 0, t0: 0, moved: false,
    longTimer: null, longOn: false, downSent: false, pinch: false, panMode: false, pinchZ: 1,
    pinchDist: 0, mid0: { x: 0, y: 0 }, pan0: { x: 0, y: 0 }, scrollAcc: 0, lastTap: 0, lastTapX: 0, lastTapY: 0 };

  function clearLong() { if (T.longTimer) { clearTimeout(T.longTimer); T.longTimer = null; } }
  function dist2(ts) { if (ts.length < 2) return 0; var dx = ts[0].clientX - ts[1].clientX, dy = ts[0].clientY - ts[1].clientY; return Math.sqrt(dx * dx + dy * dy); }
  function mid2(ts) { return { x: (ts[0].clientX + ts[1].clientX) / 2, y: (ts[0].clientY + ts[1].clientY) / 2 }; }
  function resetTouch() { clearLong(); T.active = false; T.two = false; T.id = null; T.moved = false; T.longOn = false; T.downSent = false; T.pinch = false; T.panMode = false; T.scrollAcc = 0; }

  function onTouchStart(e) {
    if (!RDP.watching) return;
    RDP.isTouch = true; e.preventDefault();
    var ts = e.touches;
    if (ts.length >= 2) {
      resetTouch(); T.active = true; T.two = true; T.mid0 = mid2(ts); T.pinchDist = dist2(ts); T.pinchZ = RDP.view.zoom;
      T.pan0 = { x: RDP.view.panX, y: RDP.view.panY }; T.t0 = Date.now(); return;
    }
    if (T.active) return;
    var p = ts[0];
    T.active = true; T.two = false; T.id = p.identifier; T.sx = T.lx = p.clientX; T.sy = T.ly = p.clientY; T.t0 = Date.now(); T.moved = false;
    if (RDP.mode === "direct") {
      var pt = rdpPoint(p.clientX, p.clientY);
      if (pt && $("rdpControl").checked) { rdpSend("mouse", { action: "down", x: pt.x, y: pt.y }); T.downSent = true; }
    } else {
      clearLong();
      T.longTimer = setTimeout(function () {
        if (!T.active || T.two || T.moved) return;
        T.longOn = true;
        if ($("rdpControl").checked) { rdpSend("mouse", { action: "down", x: RDP.ptr.x, y: RDP.ptr.y }); T.downSent = true; }
        if (navigator.vibrate) navigator.vibrate(20);
      }, 450);
    }
  }

  function onTouchMove(e) {
    if (!T.active) return; e.preventDefault();
    var ts = e.touches;
    if (T.two || ts.length >= 2) {
      if (!T.two) { T.two = true; T.mid0 = mid2(ts); T.pinchDist = dist2(ts); T.pinchZ = RDP.view.zoom; T.pan0 = { x: RDP.view.panX, y: RDP.view.panY }; T.t0 = Date.now(); }
      var mid = mid2(ts), d = dist2(ts);
      if (!T.pinch && T.pinchDist > 0 && Math.abs(d / T.pinchDist - 1) > .04) { T.pinch = true; T.panMode = false; }
      if (!T.pinch && RDP.view.zoom > 1.02 && Math.hypot(mid.x - T.mid0.x, mid.y - T.mid0.y) > 10) { T.pinch = true; T.panMode = true; }
      if (T.pinch) {
        if (T.panMode) { RDP.view.panX = T.pan0.x + (mid.x - T.mid0.x); RDP.view.panY = T.pan0.y + (mid.y - T.mid0.y); clampPan(); applyView(); }
        else setZoomAt(T.pinchZ * (T.pinchDist ? d / T.pinchDist : 1), mid.x, mid.y);
      } else if (RDP.view.zoom <= 1.02) {
        T.scrollAcc += mid.y - T.ly;
        if (Math.abs(T.scrollAcc) >= 46) { rdpSend("mouse", { action: "wheel", x: RDP.ptr.x, y: RDP.ptr.y, dy: T.scrollAcc > 0 ? 1 : -1 }); T.scrollAcc = 0; }
      }
      T.lx = mid.x; T.ly = mid.y; return;
    }
    var p = ts[0]; if (!p) return;
    if (T.id != null && p.identifier !== T.id) return;
    var dx = p.clientX - T.lx, dy = p.clientY - T.ly; T.lx = p.clientX; T.ly = p.clientY;
    if (Math.hypot(p.clientX - T.sx, p.clientY - T.sy) > 8) { T.moved = true; clearLong(); }
    if (RDP.mode === "direct") { var pt = rdpPoint(p.clientX, p.clientY); if (pt) sendMove(pt.x, pt.y); }
    else {
      var ir = $("rdpCanvas").getBoundingClientRect(); if (!ir.width) return;
      RDP.ptr.x = clamp01(RDP.ptr.x + dx / ir.width * 1.45);
      RDP.ptr.y = clamp01(RDP.ptr.y + dy / ir.height * 1.45);
      paintCursor(); sendMove(RDP.ptr.x, RDP.ptr.y);
    }
  }

  function onTouchEnd(e) {
    if (!T.active) return; e.preventDefault();
    if (e.touches.length > 0) return;
    var dur = Date.now() - T.t0;
    if (T.two) {
      if (!T.pinch && !T.moved && dur < 350) {
        var pt = RDP.mode === "direct" ? rdpPoint(T.mid0.x, T.mid0.y) : { x: RDP.ptr.x, y: RDP.ptr.y };
        if (pt) rdpSend("mouse", { action: "right", x: pt.x, y: pt.y });
      }
      resetTouch(); return;
    }
    if (RDP.mode === "direct") {
      var pend = rdpPoint(T.lx, T.ly) || rdpPoint(T.sx, T.sy);
      if (pend && T.downSent) rdpSend("mouse", { action: "up", x: pend.x, y: pend.y });
    } else {
      if (T.longOn || T.downSent) rdpSend("mouse", { action: "up", x: RDP.ptr.x, y: RDP.ptr.y });
      else if (!T.moved && dur < 350) {
        var now = Date.now(), gap = now - T.lastTap, near = Math.hypot(T.sx - T.lastTapX, T.sy - T.lastTapY) < 40;
        if (gap < 320 && near) { toggleZoomAt(T.sx, T.sy); T.lastTap = 0; }
        else { rdpSend("mouse", { action: "click", x: RDP.ptr.x, y: RDP.ptr.y }); T.lastTap = now; T.lastTapX = T.sx; T.lastTapY = T.sy; }
      }
    }
    resetTouch();
  }
  function onTouchCancel() { if (T.downSent) rdpSend("mouse", { action: "up", x: RDP.ptr.x, y: RDP.ptr.y }); resetTouch(); }

  // 键码映射
  var VK = { enter: "enter", backspace: "backspace", tab: "tab", esc: "esc", escape: "esc", space: " ",
    delete: "delete", home: "home", end: "end", pageup: "pageup", pagedown: "pagedown",
    left: "left", up: "up", right: "right", down: "down" };
  function sendKeyName(k) {
    var v = VK[k.toLowerCase()];
    if (v) rdpSend("key", { text: v });
  }
  function keyFromEvent(e) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    var k = e.key;
    if (k === "F5" || (k === "r" && (e.ctrlKey || e.metaKey))) return;
    if (k.length === 1) { if (k === " ") e.preventDefault(); rdpSend("key", { text: k }); }
    else if (VK[k.toLowerCase()]) { e.preventDefault(); sendKeyName(k); }
  }

  function mount() {
    RDP.alive = true;
    RDP.control = !!($("rdpControl") && $("rdpControl").checked);
    $("btnWatch").onclick = function () { RDP.watching ? stopWatch() : startWatch(); };
    $("rdpControl").onchange = function () {
      RDP.control = this.checked;
      updateRdpUi();
      if ($("rdpControl").checked) rdpSend("mouse", { action: "move", x: RDP.ptr.x, y: RDP.ptr.y });
    };
    $("rdpDevice").onchange = function () { RDP.device = $("rdpDevice").value; if (RDP.watching) { stopWatch(); startWatch(); } };

    var stage = $("rdpStage");
    stage.addEventListener("click", function (e) {
      if (RDP.isTouch || !RDP.watching || !$("rdpControl").checked) return;
      var p = rdpPoint(e.clientX, e.clientY); if (p) rdpSend("mouse", { action: "click", x: p.x, y: p.y });
      stage.focus();
    });
    stage.addEventListener("dblclick", function (e) {
      if (RDP.isTouch) { e.preventDefault(); return; }
      var p = rdpPoint(e.clientX, e.clientY); if (p && RDP.watching && $("rdpControl").checked) rdpSend("mouse", { action: "dbl", x: p.x, y: p.y });
    });
    stage.addEventListener("contextmenu", function (e) {
      e.preventDefault(); if (RDP.isTouch) return;
      var p = rdpPoint(e.clientX, e.clientY); if (p && RDP.watching && $("rdpControl").checked) rdpSend("mouse", { action: "right", x: p.x, y: p.y });
    });
    stage.addEventListener("wheel", function (e) {
      if (!RDP.watching || !$("rdpControl").checked) return; e.preventDefault();
      var p = rdpPoint(e.clientX, e.clientY); if (p) rdpSend("mouse", { action: "wheel", x: p.x, y: p.y, dy: e.deltaY > 0 ? 1 : -1 });
    }, { passive: false });
    stage.addEventListener("keydown", keyFromEvent);

    var opts = { passive: false };
    stage.addEventListener("touchstart", onTouchStart, opts);
    stage.addEventListener("touchmove", onTouchMove, opts);
    stage.addEventListener("touchend", onTouchEnd, opts);
    stage.addEventListener("touchcancel", onTouchCancel, opts);

    // 模式
    $("rdpModeTp").onclick = function () { RDP.mode = "touchpad"; updateRdpUi(); toastHint("触控板：滑动移动指针，轻点左键，长按拖动，双指轻点右键，双指滑动滚轮，双击放大"); };
    $("rdpModeDir").onclick = function () { RDP.mode = "direct"; updateRdpUi(); toastHint("直接触屏：点哪点哪，按住拖动"); };

    // 缩放 / 全屏 / 重连 / 断开
    $("rdpZoomIn").onclick = function () { setZoomAt(RDP.view.zoom * 1.4); };
    $("rdpZoomOut").onclick = function () { setZoomAt(RDP.view.zoom / 1.4); };
    $("rdpZoomReset").onclick = resetView;
    $("rdpNative").onclick = function () {
      RDP.native = !RDP.native;
      $("rdpStage").classList.toggle("native", RDP.native);
      resetView(); updateRdpUi();
      toastHint(RDP.native ? "已切换 1:1 原始像素，可拖动滚动条查看全屏" : "已切换适应窗口");
    };
    $("rdpFull").onclick = function () {
      if (!document.fullscreenElement) { (stage.requestFullscreen || stage.webkitRequestFullscreen || function () { }).call(stage); }
      else document.exitFullscreen();
    };
    $("rdpReconnect").onclick = function () { if (RDP.watching) { stopWatch(); startWatch(); } };
    $("rdpStop").onclick = stopWatch;

    // 特殊键
    document.querySelectorAll("#rdpKeys .key-btn[data-key]").forEach(function (b) {
      b.onclick = function () { sendKeyName(b.getAttribute("data-key")); };
    });

    // 键盘（软键盘）
    var kbd = $("kbdInput");
    $("btnKeyboard").onclick = function () { kbd.value = ""; kbd.focus(); };
    kbd.addEventListener("keydown", function (e) {
      if (e.key === "Enter") { e.preventDefault(); sendKeyName("enter"); }
      else if (e.key.length === 1) { rdpSend("key", { text: e.key }); }
      else keyFromEvent(e);
    });
    // 粘贴：读本机剪贴板 → 发送文本
    $("btnPaste").onclick = async function () {
      try {
        var txt = await navigator.clipboard.readText();
        if (!txt) return toastHint("剪贴板为空");
        rdpSend("key", { text: txt });
        toastHint("已粘贴 " + txt.length + " 个字符");
      } catch (err) { toastHint("无法读取剪贴板，请手动长按输入"); }
    };

    // 管理员/分享进入：加载目标空间设备列表
    if (isForeign() && !RDP.extTried) {
      RDP.extTried = true;
      SE.api("/api/teams/" + encodeURIComponent(RDP.reqCode)).then(function (d) {
        if (!RDP.alive) return;
        if (d && d.ok) { RDP.extMembers = d.members || []; renderRdp(); if (RDP.reqDev) startWatch(); }
        else SE.toast((d && d.error) || "无法读取目标空间", "err");
      });
    } else if (RDP.reqDev) {
      clearTimeout(RDP.autoTimer);
      RDP.autoTimer = setTimeout(function () {
        RDP.autoTimer = null;
        if (!RDP.alive) return;
        renderRdp(); startWatch();
      }, 500);
    }

    // 滚动条
    $("scrollUp").onclick = function () { rdpSend("mouse", { action: "wheel", x: RDP.ptr.x, y: RDP.ptr.y, dy: -1 }); moveThumb(-1); };
    $("scrollDown").onclick = function () { rdpSend("mouse", { action: "wheel", x: RDP.ptr.x, y: RDP.ptr.y, dy: 1 }); moveThumb(1); };
    var thumbPos = 0;
    function moveThumb(dir) {
      var th = $("scrollThumb"); if (!th) return;
      thumbPos = Math.min(46, Math.max(0, thumbPos + dir * 8));
      th.style.transform = "translateY(" + thumbPos + "px)";
    }

    function toastHint(msg) {
      var h = $("rdpHint"); if (!h) return;
      h.textContent = msg; h.classList.add("show");
      clearTimeout(RDP.hintTimer); RDP.hintTimer = setTimeout(function () { h.classList.remove("show"); }, 2200);
    }
  }

  function unmount() {
    // 页面被原地切走时的收尾。此时本页的 DOM 已经不在了，所以不能走 stopWatch
    // （它会去改画布和按钮），只回收连接、解码器、定时器和未发完的输入。
    RDP.alive = false; RDP.watching = false;
    clearTimeout(RDP.timer); clearTimeout(RDP.waitTimer); clearTimeout(RDP.moveTimer);
    clearTimeout(RDP.autoTimer); clearTimeout(RDP.hintTimer); clearLong();
    RDP.timer = RDP.waitTimer = RDP.moveTimer = RDP.autoTimer = RDP.hintTimer = null;
    RDP.pending = null; RDP.latestBlob = null; RDP.inFlight = false;
    if (RDP.control && T.downSent && RDP.device) {
      // 鼠标键还按着就切走了：补发一个松开，否则对端会一直停在按下状态
      SE.post("/api/teams/" + encodeURIComponent(apiCode()) + "/commands",
        { type: "mouse", deviceId: RDP.device, payload: { action: "up", x: RDP.ptr.x, y: RDP.ptr.y } }).catch(function () { });
    }
    resetTouch();
    if (RDP.ws) {
      // 断开前松开可能按着的鼠标键，避免对端一直处于按下状态
      try { RDP.ws.onclose = null; RDP.ws.close(); } catch (e) { }
      RDP.ws = null;
    }
    closeDecoder();
  }

  SE.register("rdp", { mount: mount, render: renderRdp, unmount: unmount });
})();
