/* 远程桌面页 */
(function () {
  "use strict";
  var $ = SE.$, t = SE.t, esc = SE.esc;

  var RDP = { watching: false, device: "", timer: null, fps: 0, lastTs: 0, frames: 0, fpsAt: 0 };

  function renderRdp() {
    var ms = SE.detail && SE.detail.members || [];
    var sel = $("rdpDevice");
    var old = RDP.device || sel.value;
    sel.innerHTML = ms.length ? ms.map(function (m) {
      return '<option value="' + esc(m.deviceId) + '">' + esc(m.deviceName) + (m.viewing ? t("rdp.live") : "") + "</option>";
    }).join("") : '<option value="">' + t("rdp.none") + "</option>";
    if (old && ms.some(function (m) { return m.deviceId === old; })) sel.value = old;
    updateRdpUi();
  }

  function updateRdpUi() {
    $("btnWatch").textContent = RDP.watching ? t("rdp.stop") : t("rdp.watch");
    $("btnWatch").classList.toggle("danger", RDP.watching);
    var st = $("rdpStatus");
    if (RDP.watching) st.textContent = t("rdp.fps", { d: RDP.device.slice(0, 8), f: RDP.fps });
    else st.textContent = t("rdp.na");
    $("rdpStage").classList.toggle("live", RDP.watching && $("rdpControl").checked);
  }

  function startWatch() {
    if (!SE.team) { SE.toast(t("msg.selTeam"), "err"); return; }
    var dev = $("rdpDevice").value;
    if (!dev) { SE.toast(t("rdp.none"), "err"); return; }
    RDP.watching = true; RDP.device = dev; RDP.frames = 0; RDP.fpsAt = Date.now(); RDP.lastTs = 0;
    $("rdpEmpty").hidden = true; $("rdpStage").classList.add("live");
    updateRdpUi(); pullLoop();
  }

  function stopWatch() {
    RDP.watching = false;
    clearTimeout(RDP.timer); RDP.timer = null;
    var img = $("rdpImg"); img.hidden = true; img.removeAttribute("src");
    $("rdpEmpty").hidden = false; $("rdpStage").classList.remove("live");
    updateRdpUi();
  }

  async function pullLoop() {
    if (!RDP.watching) return;
    var t0 = Date.now();
    try {
      var r = await fetch(SE.apiBase() + "/api/teams/" + encodeURIComponent(SE.team) + "/frame/" + encodeURIComponent(RDP.device) + "?after=" + RDP.lastTs,
        { headers: { "X-Auth-Token": SE.token } });
      if (r.status === 204) { /* 无新画面 */ }
      else if (r.ok) {
        var blob = await r.blob();
        if (blob.size > 0) {
          var img = $("rdpImg");
          if (img._url) URL.revokeObjectURL(img._url);
          img._url = URL.createObjectURL(blob);
          img.src = img._url; img.hidden = false;
          RDP.lastTs = parseInt(r.headers.get("X-Frame-Ts") || "0", 10) || RDP.lastTs;
          RDP.frames++;
          var now = Date.now();
          if (now - RDP.fpsAt >= 3000) {
            RDP.fps = Math.round(RDP.frames * 1000 / (now - RDP.fpsAt));
            RDP.frames = 0; RDP.fpsAt = now;
          }
        }
      } else if (r.status === 404) { /* 等待首帧 */ }
      else {
        var d = {}; try { d = await r.json(); } catch (e) { }
        if (d.error) { SE.toast(d.error, "err"); stopWatch(); return; }
      }
    } catch (e) { /* 网络抖动 */ }
    updateRdpUi();
    if (RDP.watching) RDP.timer = setTimeout(pullLoop, Math.max(0, 180 - (Date.now() - t0)));
  }

  function rdpSend(type, payload) {
    if (!RDP.watching || !$("rdpControl").checked) return;
    SE.post("/api/teams/" + SE.team + "/commands", { type: type, deviceId: RDP.device, payload: payload });
  }
  function rdpPoint(e) {
    var img = $("rdpImg"), rect = img.getBoundingClientRect();
    if (!img.naturalWidth) return null;
    return { x: Math.min(1, Math.max(0, (e.clientX - rect.left) / rect.width)),
             y: Math.min(1, Math.max(0, (e.clientY - rect.top) / rect.height)) };
  }

  function mount() {
    $("btnWatch").onclick = function () { RDP.watching ? stopWatch() : startWatch(); };
    $("rdpControl").onchange = updateRdpUi;
    $("rdpDevice").onchange = function () { RDP.device = $("rdpDevice").value; if (RDP.watching) { stopWatch(); startWatch(); } };
    var stage = $("rdpStage");
    stage.addEventListener("click", function (e) {
      if (!RDP.watching || !$("rdpControl").checked) return;
      var p = rdpPoint(e); if (p) rdpSend("mouse", { action: "click", x: p.x, y: p.y });
      stage.focus();
    });
    stage.addEventListener("dblclick", function (e) {
      var p = rdpPoint(e); if (p && RDP.watching && $("rdpControl").checked) rdpSend("mouse", { action: "dbl", x: p.x, y: p.y });
    });
    stage.addEventListener("contextmenu", function (e) {
      e.preventDefault();
      var p = rdpPoint(e); if (p && RDP.watching && $("rdpControl").checked) rdpSend("mouse", { action: "right", x: p.x, y: p.y });
    });
    stage.addEventListener("wheel", function (e) {
      if (!RDP.watching || !$("rdpControl").checked) return;
      e.preventDefault();
      var p = rdpPoint(e); if (p) rdpSend("mouse", { action: "wheel", x: p.x, y: p.y, dy: e.deltaY > 0 ? 1 : -1 });
    }, { passive: false });
    stage.addEventListener("keydown", function (e) {
      if (!RDP.watching || !$("rdpControl").checked) return;
      var k = e.key;
      if (k === "F5" || (k === "r" && (e.ctrlKey || e.metaKey))) return;
      if (k.length === 1 && !e.ctrlKey && !e.altKey && !e.metaKey) {
        if (k === " ") e.preventDefault();
        rdpSend("key", { text: k });
      } else {
        var specials = ["Enter", "Backspace", "Tab", "Escape", "Delete", "Home", "End", "PageUp", "PageDown", "ArrowLeft", "ArrowUp", "ArrowRight", "ArrowDown"];
        if (specials.indexOf(k) >= 0) {
          e.preventDefault();
          var map = { Enter: "enter", Backspace: "backspace", Tab: "tab", Escape: "esc", Delete: "delete",
            Home: "home", End: "end", PageUp: "pageup", PageDown: "pagedown",
            ArrowLeft: "left", ArrowUp: "up", ArrowRight: "right", ArrowDown: "down" };
          rdpSend("key", { text: map[k] });
        }
      }
    });
  }

  SE.register("rdp", { mount: mount, render: renderRdp });
})();
