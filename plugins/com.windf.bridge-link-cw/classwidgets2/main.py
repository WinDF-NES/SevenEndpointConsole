"""SevenEndpoint link for Class Widgets 2.

The host injects the real ClassWidgets.SDK and PySide6 modules. The rule engine
is kept in linkage.py so matching and validation remain testable without Qt.
"""
from __future__ import annotations

import json
import os
from datetime import datetime
from typing import Any

from ClassWidgets.SDK import CW2Plugin, ConfigBaseModel, PluginAPI
from pydantic import Field
from PySide6.QtCore import Property, QObject, QTimer, QUrl, Signal, Slot
from PySide6.QtNetwork import QNetworkAccessManager, QNetworkReply, QNetworkRequest

try:
    from .linkage import DEFAULT_RULES_JSON, LinkageRules
except ImportError:  # Class Widgets loads entry files outside package context.
    from linkage import DEFAULT_RULES_JSON, LinkageRules


class LinkConfig(ConfigBaseModel):
    enabled: bool = True
    bridge_port: int = Field(default=29527, ge=1024, le=65535)
    poll_interval_ms: int = Field(default=1000, ge=500, le=10000)
    rules_json: str = DEFAULT_RULES_JSON


class TargetModel(QObject):
    """One independently targetable component model with batched change signals."""

    changed = Signal()

    def __init__(self, parent: QObject | None = None):
        super().__init__(parent)
        self._values: dict[str, Any] = {
            "title": "",
            "value": "",
            "detail": "",
            "tone": "muted",
            "progress": 0.0,
            "online": False,
        }

    def apply(self, values: dict[str, Any]) -> None:
        normalized = dict(self._values)
        for key in ("title", "value", "detail", "tone"):
            normalized[key] = str(values.get(key, normalized[key]))
        try:
            normalized["progress"] = max(0.0, min(100.0, float(values.get("progress", 0))))
        except (TypeError, ValueError):
            normalized["progress"] = 0.0
        normalized["online"] = bool(values.get("online", False))
        if normalized == self._values:
            return
        self._values = normalized
        self.changed.emit()

    @Property(str, notify=changed)
    def title(self) -> str:
        return self._values["title"]

    @Property(str, notify=changed)
    def value(self) -> str:
        return self._values["value"]

    @Property(str, notify=changed)
    def detail(self) -> str:
        return self._values["detail"]

    @Property(str, notify=changed)
    def tone(self) -> str:
        return self._values["tone"]

    @Property(float, notify=changed)
    def progress(self) -> float:
        return self._values["progress"]

    @Property(bool, notify=changed)
    def online(self) -> bool:
        return self._values["online"]


class Plugin(CW2Plugin):
    """Plugin lifecycle, host events and local Bridge polling."""

    notice = Signal(str)

    def __init__(self, api: PluginAPI) -> None:
        super().__init__(api)
        self.config = LinkConfig()
        self._rules = LinkageRules(DEFAULT_RULES_JSON)
        self._models = {target: TargetModel(self) for target in ("security", "scan", "course")}
        self._subscriptions: list[tuple[Any, Any]] = []
        self._disposed = False
        self._settings_page = "assets/settings.qml"
        self._last_dispatch_error = ""

        # Notification provider (in-app + optional OS toast). The SDK exposes
        # api.notification with register_provider/push; older 0.6.x hosts may
        # lack it, so every call is best-effort and never blocks polling.
        self._notifier = None
        self._notifier_ready = False
        # Notification debug ledger: every push attempt lands here so the
        # settings page can answer "did it actually fire, and through which
        # calling convention" without a debugger attached.
        self._notify_log: list[dict[str, Any]] = []
        self._notify_ok = 0
        self._notify_fail = 0
        self._notify_channel = ""
        self._notify_last_error = ""
        self._notify_init_error = ""
        self._last_test_id = 0
        self._last_scan_active = False
        self._last_verdict = ""
        self._last_threats = 0
        self._offline_announced = False

        # Port probing mirrors the ClassIsland client: the console can move the
        # Bridge off 29527, so a single hard-coded port would silently strand
        # this plugin. Try the configured port, then shipped defaults + env.
        self._resolved_port: int | None = None
        self._probe_index = 0

        # QNetworkAccessManager is asynchronous: polling a cold or closed local
        # port never blocks Class Widgets' UI thread. A single in-flight reply
        # also prevents a slow endpoint from accumulating overlapping requests.
        self._network = QNetworkAccessManager(self)
        self._reply: QNetworkReply | None = None
        self._timer = QTimer(self)
        self._timer.timeout.connect(self._poll_bridge)
        self._state = self._initial_state()

    # ------------------------- lifecycle -------------------------

    def on_load(self) -> None:
        super().on_load()
        if not self.pid:
            self.notice.emit("插件缺少 id，无法初始化")
            return

        try:
            self.api.config.register_plugin_model(self.pid, self.config)
        except Exception as error:
            # The default model is still usable; registration failure must not
            # leave three half-initialised widgets behind.
            print(f"[SevenEndpoint/CW2] config registration failed: {error}")
            self.notice.emit(f"配置读取失败，已使用默认值：{error}")
        self._reload_rules()

        widgets = (
            ("security", "SevenEndpoint 安全状态", "assets/security.qml"),
            ("scan", "SevenEndpoint 实时扫描", "assets/scan.qml"),
            ("course", "SevenEndpoint 课程联动", "assets/course.qml"),
        )
        for target, name, qml_path in widgets:
            try:
                self.api.widgets.register(
                    widget_id=f"com.windf.bridge-link.{target}",
                    name=name,
                    qml_path=qml_path,
                    backend_obj=self._models[target],
                )
            except Exception as error:
                print(f"[SevenEndpoint/CW2] widget {target} registration failed: {error}")
                self.notice.emit(f"组件 {name} 注册失败：{error}")

        try:
            self.api.ui.register_settings_page(
                qml_path=self._settings_page,
                title="SevenEndpoint 联动",
                icon="ic_fluent_link_20_regular",
            )
        except Exception as error:
            print(f"[SevenEndpoint/CW2] settings registration failed: {error}")
            self.notice.emit(f"设置页注册失败：{error}")

        self._init_notifier()

        self._subscribe(self.api.runtime.updated, self._on_runtime_event)
        self._subscribe(self.api.runtime.statusChanged, self._on_runtime_event)
        self._subscribe(self.api.runtime.entryChanged, self._on_runtime_event)
        self._refresh_runtime()
        self._restart_polling()
        self._dispatch()

    def on_unload(self) -> None:
        if self._disposed:
            return
        self._disposed = True
        self._timer.stop()
        self._disconnect(self._timer.timeout, self._poll_bridge)
        for signal, slot in self._subscriptions:
            self._disconnect(signal, slot)
        self._subscriptions.clear()
        self._stop_reply()
        try:
            self.api.ui.unregister_settings_page(self._settings_page)
        except Exception as error:
            print(f"[SevenEndpoint/CW2] settings cleanup failed: {error}")

        # WidgetsAPI currently has no public unregister call. Models remain
        # parented to this QObject until Qt tears them down, but no network or
        # runtime event can reach them after this point.
        for model in self._models.values():
            model.apply({
                "title": "SevenEndpoint 联动已卸载",
                "value": "已停止",
                "detail": "",
                "tone": "muted",
                "progress": 0,
                "online": False,
            })
        self._models.clear()
        super().on_unload()

    def _subscribe(self, signal: Any, slot: Any) -> None:
        try:
            signal.connect(slot)
            self._subscriptions.append((signal, slot))
        except Exception as error:
            print(f"[SevenEndpoint/CW2] event subscription failed: {error}")
            self.notice.emit(f"事件订阅失败：{error}")

    @staticmethod
    def _disconnect(signal: Any, slot: Any) -> None:
        try:
            signal.disconnect(slot)
        except (RuntimeError, TypeError):
            pass

    # ------------------------- settings -------------------------

    @Slot(result=str)
    def get_settings_json(self) -> str:
        return json.dumps(self.config.model_dump(), ensure_ascii=False)

    @Slot(str)
    def apply_settings_json(self, raw: str) -> None:
        if self._disposed:
            return
        try:
            validated = LinkConfig.model_validate_json(raw)
            LinkageRules(validated.rules_json)  # Validate before mutating live config.
            for field in ("enabled", "bridge_port", "poll_interval_ms", "rules_json"):
                setattr(self.config, field, getattr(validated, field))
            self.api.config.save()
            self._reload_rules()
            self._refresh_runtime()
            self._restart_polling()
            self._dispatch()
            self.notice.emit(f"配置已保存并应用（{self._rules.count} 条规则）")
        except Exception as error:
            print(f"[SevenEndpoint/CW2] settings rejected: {error}")
            self.notice.emit(f"配置未应用：{error}")

    @Slot()
    def reset_rules(self) -> None:
        if self._disposed:
            return
        self.config.rules_json = DEFAULT_RULES_JSON
        try:
            self.api.config.save()
        except Exception as error:
            self.notice.emit(f"规则已恢复，但保存失败：{error}")
        self._reload_rules()
        self._dispatch()
        self.notice.emit("已恢复默认联动规则")

    @Slot()
    def refresh_now(self) -> None:
        if self._disposed:
            return
        self._refresh_runtime()
        self._poll_bridge()
        self._dispatch()
        self.notice.emit("已发起刷新")

    # ------------------------- notification debug -------------------------
    # Two slots back the settings page's "通知调试" block. They exist because
    # "no toast appeared" has three very different causes — host has no
    # notification API, provider registration returned None, or push() threw on
    # a signature the host does not accept — and guessing between them from the
    # widget alone is impossible.

    @Slot(result=str)
    def get_notify_debug_json(self) -> str:
        api = getattr(self.api, "notification", None)
        provider = self._notifier
        version = ""
        try:
            version = str(getattr(self.api, "version", "") or "")
        except Exception:
            version = ""
        payload = {
            "host_api": type(api).__name__ if api is not None else "",
            "host_version": version,
            "registered": provider is not None,
            "provider": getattr(provider, "name", "") if provider is not None else "",
            # Which channels the host will actually render. A provider with
            # system-only can "dispatch" and still show nothing when Windows
            # toast permission is off — the debug panel must surface that.
            "app_notify": getattr(provider, "use_app_notify", None) if provider is not None else None,
            "system_notify": getattr(provider, "use_system_notify", None) if provider is not None else None,
            "channel": self._notify_channel,
            "ok": self._notify_ok,
            "fail": self._notify_fail,
            "last_error": self._notify_last_error,
            "init_error": self._notify_init_error,
            "log": self._notify_log[-6:],
        }
        return json.dumps(payload, ensure_ascii=False)

    @Slot(str, result=str)
    def send_test_notification(self, level: str) -> str:
        """Push a test toast with the requested level and return the outcome.

        ``level`` is "warning" or anything else for info. The settings page
        prints the returned JSON verbatim, so a failing host shows the real
        exception text instead of a silent no-op.
        """
        if self._disposed:
            return json.dumps({"ok": False, "error": "插件已卸载"}, ensure_ascii=False)
        if self._notifier is None:
            self._init_notifier(force=True)
        warn = str(level or "").strip().lower().startswith("warn")
        numeric = 2 if warn else 0
        name = "警告级" if warn else "信息级"
        title = "SevenEndpoint 通知调试"
        content = (f"{name}测试消息 · 若本行出现在 Class Widgets 通知里，说明通道正常"
                   if warn else f"{name}测试消息 · 通道验证 OK")
        ok, channel, error = self._push(title, content, numeric)
        self._record_notify(title, numeric, ok, channel, error)
        return json.dumps({
            "ok": ok,
            "channel": channel,
            "error": error,
            "registered": self._notifier is not None,
            "init_error": self._notify_init_error,
        }, ensure_ascii=False)

    @Slot(result=str)
    def retry_notifier(self) -> str:
        """Re-run provider registration (host API may have been ready late)."""
        self._init_notifier(force=True)
        return self.get_notify_debug_json()

    def _reload_rules(self) -> None:
        try:
            self._rules = LinkageRules(self.config.rules_json)
        except Exception as error:
            print(f"[SevenEndpoint/CW2] invalid rules, using defaults: {error}")
            self._rules = LinkageRules(DEFAULT_RULES_JSON)
            self.notice.emit(f"规则无效，已临时使用默认规则：{error}")

    # ------------------------- notifications -------------------------

    def _init_notifier(self, force: bool = False) -> None:
        """Register the SDK notification provider. Best-effort: a host without
        api.notification simply gets no toasts; widget polling stays intact.

        ``force`` re-runs the registration even when a previous attempt was
        already made, so the debug panel's "重新初始化通道" button can recover
        from a host that registered late during startup.
        """
        if self._disposed:
            return
        if self._notifier_ready and not force:
            return
        self._notifier_ready = True
        self._notify_init_error = ""
        provider_id = "com.windf.bridge-link.notify"
        try:
            notification = getattr(self.api, "notification", None)
            if notification is None:
                self._notify_init_error = "宿主没有 notification API"
                print("[SevenEndpoint/CW2] host has no notification API; toasts disabled")
                return
            # Absolute icon path: relative names may not resolve from the host's
            # working directory and can abort provider registration.
            icon_path = ""
            try:
                from pathlib import Path
                candidate = Path(__file__).resolve().parent / "icon.png"
                if candidate.exists():
                    icon_path = str(candidate)
            except Exception:
                pass
            kwargs = dict(
                provider_id=provider_id,
                name="SevenEndpoint 防护提醒",
                # App notification is the one the user actually sees: the host
                # renders its own card above everything. System notifications
                # alone are silently dropped whenever Windows focus assist (or
                # a disabled toast permission) is on, which is exactly what
                # "dispatched but nothing appeared" looked like.
                use_app_notify=True,
                use_system_notify=True,
            )
            if icon_path:
                kwargs["icon"] = icon_path
            provider = None
            try:
                provider = notification.register_provider(**kwargs)
            except TypeError:
                # Older hosts may not accept use_system_notify / icon kwargs.
                try:
                    provider = notification.register_provider(provider_id, "SevenEndpoint 防护提醒")
                except Exception:
                    provider = None
            if provider is None:
                # register may return None when the provider already exists.
                for getter in (
                    lambda: notification.get_provider(provider_id),
                    lambda: notification.get_provider(provider_id, "SevenEndpoint 防护提醒"),
                ):
                    try:
                        provider = getter()
                        if provider is not None:
                            break
                    except Exception:
                        continue
            self._notifier = provider
            if provider is None:
                self._notify_init_error = "register_provider 返回空（宿主未提供通道）"
                print("[SevenEndpoint/CW2] notification provider returned None; toasts disabled")
        except Exception as error:
            self._notify_init_error = str(error)
            print(f"[SevenEndpoint/CW2] notification provider unavailable: {error}")
            self._notifier = None

    def _notify(self, title: str, content: str, level: int = 0) -> bool:
        """Push one toast and record the outcome for the debug panel."""
        ok, channel, error = self._push(title, content, level)
        self._record_notify(title, level, ok, channel, error)
        return ok

    def _push(self, title: str, content: str, level: int) -> tuple[bool, str, str]:
        """Push one toast. All failures are swallowed — notifications are a
        convenience, never a reason to break the data link.

        The real host signature (see Class-Widgets-2 notification/provider.py)
        is a positional Slot: push(int level, str title, str message,
        int duration, bool closable). The SDK markdown doc's
        ``push(title=..., content=...)`` example is outdated; passing those
        keywords raises TypeError on 0.6.x/0.7.x hosts. Try the real signature
        first, then fall back to the documented keyword form for older hosts.
        """
        provider = self._notifier
        if provider is None or self._disposed:
            return False, "", self._notify_init_error or "通知通道未注册"
        # NotificationLevel.INFO = 0, WARNING = 2.
        attempts = (
            ("positional", lambda: provider.push(level, title, content, 4000, True)),
            ("kwargs-message", lambda: provider.push(title=title, message=content)),
            ("kwargs-content", lambda: provider.push(title=title, content=content)),
        )
        last_error = ""
        for channel, push in attempts:
            try:
                push()
                return True, channel, ""
            except (TypeError, ValueError) as error:
                # Signature mismatch: try the next calling convention.
                last_error = str(error)
                continue
            except Exception as error:
                print(f"[SevenEndpoint/CW2] notification push failed: {error}")
                return False, channel, str(error)
        print(f"[SevenEndpoint/CW2] notification push failed (all signatures): {last_error}")
        return False, "", last_error or "三种调用签名全部失败"

    def _record_notify(self, title: str, level: int, ok: bool,
                       channel: str, error: str) -> None:
        if ok:
            self._notify_ok += 1
            self._notify_channel = channel
            self._notify_last_error = ""
        else:
            self._notify_fail += 1
            self._notify_last_error = error
        self._notify_log.append({
            "time": datetime.now().strftime("%H:%M:%S"),
            "title": title,
            "level": level,
            "ok": ok,
            "channel": channel,
            "error": error,
        })
        del self._notify_log[:-12]

    def _evaluate_notifications(self, payload: dict[str, Any]) -> None:
        """Console-pushed test notice + scan lifecycle, mirroring the CI-side
        provider. Called once per successful poll; dedupe via monotonic ids and
        edge detection so a toast fires once, not every second."""
        if self._disposed:
            return

        # 1) Explicit test notification from the console's plugin page.
        test = payload.get("testNotification")
        if isinstance(test, dict):
            try:
                test_id = int(test.get("id") or 0)
            except (TypeError, ValueError):
                test_id = 0
            if test_id > 0 and test_id != self._last_test_id:
                self._last_test_id = test_id
                title = str(test.get("title") or "SevenEndpoint 测试通知")
                body = str(test.get("body") or "来自 SevenEndpoint 控制台的调试消息")
                # The console may ask for a warning-level toast so the debug
                # button can verify both colours; absent means info.
                self._notify(f"测试通知 · {title}", body,
                             2 if self._as_int(test.get("level")) >= 2 else 0)

        # 2) Scan lifecycle: start / threat found / result verdict.
        scan = payload.get("scan")
        if not isinstance(scan, dict):
            scan = {}
        active = bool(scan.get("active", False))
        threats = self._as_int(scan.get("threats"))
        verdict = str(scan.get("verdict") or "")
        source = str(scan.get("source") or "engine")

        if active and threats > 0 and self._last_threats == 0:
            self._notify("SevenEndpoint 发现威胁", f"已发现 {threats} 项威胁 · 来源 {self._source_name(source)}")
        self._last_threats = threats

        if active and not self._last_scan_active:
            self._notify("SevenEndpoint 开始扫描", f"来源：{self._source_name(source)}")
        self._last_scan_active = active

        if not active and verdict and verdict != self._last_verdict:
            self._last_verdict = verdict
            self._notify(f"扫描{self._verdict_name(verdict)}",
                         f"来源：{self._source_name(source)} · 威胁 {threats}")

    @staticmethod
    def _source_name(source: str) -> str:
        return {"engine": "本地引擎", "guard": "下载防护", "usb": "U 盘扫描"}.get(source, "扫描")

    @staticmethod
    def _verdict_name(verdict: str) -> str:
        return {"clean": "完成（安全）", "threats": "完成（发现威胁）",
                "canceled": "已取消", "error": "出错", "blocked": "已拦截"}.get(verdict, "完成")

    # ------------------------- Bridge polling -------------------------

    def _restart_polling(self) -> None:
        self._stop_reply()
        self._timer.stop()
        # Settings (port / interval / rules) may have changed — forget the
        # previously resolved port and re-probe from the top.
        self._resolved_port = None
        self._probe_index = 0
        if not self.config.enabled or self._disposed:
            self._dispatch()
            return
        self._timer.start(self.config.poll_interval_ms)
        QTimer.singleShot(0, self._poll_bridge)

    def _candidate_ports(self) -> list[int]:
        """Probe order mirrors the CI client: env override, configured port,
        then the console's quick-port defaults."""
        ports: list[int] = []

        def add(value: Any) -> None:
            try:
                port = int(value)
            except (TypeError, ValueError):
                return
            if 1024 <= port <= 65535 and port not in ports:
                ports.append(port)

        add(os.environ.get("SEVENENDPOINT_BRIDGE_PORT"))
        add(self.config.bridge_port)
        for default in (29527, 30000, 40000):
            add(default)
        return ports

    def _current_port(self) -> int:
        if self._resolved_port is not None:
            return self._resolved_port
        candidates = self._candidate_ports()
        if not candidates:
            return self.config.bridge_port
        return candidates[self._probe_index % len(candidates)]

    def _poll_bridge(self) -> None:
        if self._disposed or not self.config.enabled or self._reply is not None:
            return
        port = self._current_port()
        request = QNetworkRequest(QUrl(f"http://127.0.0.1:{port}/api/status"))
        request.setTransferTimeout(2000)
        reply = self._network.get(request)
        self._reply = reply
        reply.finished.connect(lambda reply=reply, p=port: self._on_reply(reply, p))

    def _on_reply(self, reply: QNetworkReply, port: int) -> None:
        if reply is not self._reply:
            reply.deleteLater()
            return
        self._reply = None
        try:
            if self._disposed:
                return
            http_status = reply.attribute(QNetworkRequest.Attribute.HttpStatusCodeAttribute)
            if reply.error() != QNetworkReply.NetworkError.NoError:
                raise RuntimeError(reply.errorString())
            if http_status is not None and int(http_status) != 200:
                raise RuntimeError(f"HTTP {int(http_status)}")
            payload = json.loads(bytes(reply.readAll()).decode("utf-8"))
            if not isinstance(payload, dict):
                raise ValueError("Bridge 返回值不是 JSON 对象")
            # This port answered: lock it so subsequent polls skip the probe.
            self._resolved_port = port
            self._apply_bridge_payload(payload)
            self._evaluate_notifications(payload)
        except Exception as error:
            # Only advance the probe while unresolved, so a console that moved
            # ports is rediscovered — but a resolved port that momentarily
            # errors does not cause a needless port scan.
            if self._resolved_port is None:
                self._probe_index += 1
            else:
                self._resolved_port = None
                self._probe_index = 0
            self._mark_offline(str(error))
        finally:
            reply.deleteLater()
            if not self._disposed:
                self._dispatch()

    def _stop_reply(self) -> None:
        reply = self._reply
        self._reply = None
        if reply is None:
            return
        try:
            reply.abort()
        except (RuntimeError, TypeError):
            pass
        reply.deleteLater()

    def _apply_bridge_payload(self, payload: dict[str, Any]) -> None:
        scan = payload.get("scan")
        if not isinstance(scan, dict):
            scan = {}
        self._offline_announced = False
        self._state["bridge"] = {
            "online": True,
            "port": self._resolved_port or self.config.bridge_port,
            "error": "",
        }
        self._state["protection"] = {
            "status": str(payload.get("protectionStatus") or "未知"),
            "engine": str(payload.get("engine") or "未知"),
            "interceptions": self._as_int(payload.get("interceptions")),
            "quarantine": self._as_int(payload.get("quarantine")),
        }
        self._state["scan"] = {
            "active": bool(scan.get("active", False)),
            "percent": self._as_int(scan.get("percent")),
            "checked": self._as_int(scan.get("checked")),
            "total": self._as_int(scan.get("total")),
            "threats": self._as_int(scan.get("threats")),
            "source": str(scan.get("source") or "engine"),
            "current": str(scan.get("current") or ""),
            "phase": str(scan.get("phase") or ""),
            "verdict": str(scan.get("verdict") or ""),
        }

    def _mark_offline(self, error: str) -> None:
        self._state["bridge"] = {
            "online": False,
            "port": self.config.bridge_port,
            "error": error,
        }
        self._state["protection"] = {
            "status": "未知", "engine": "未知", "interceptions": 0, "quarantine": 0,
        }
        # Never let a stale threat from the last successful reply override the
        # offline rule after the console closes.
        self._state["scan"] = self._initial_state()["scan"]
        # Announce the transition once (edge-triggered), not every failed poll.
        if not self._offline_announced:
            self._offline_announced = True
            self._notify("SevenEndpoint 未连接", "本机 Bridge 未响应 · 请确认控制台运行且已开启联动")
        self._last_scan_active = False
        self._last_threats = 0
        self._last_verdict = ""

    # ------------------------- runtime and target updates -------------------------

    def _on_runtime_event(self, *_args: Any) -> None:
        if self._disposed:
            return
        self._refresh_runtime()
        self._dispatch()

    def _refresh_runtime(self) -> None:
        try:
            runtime = self.api.runtime
            subject = runtime.current_subject or {}
            entry = runtime.current_entry or {}
            remaining = runtime.remaining_time or {}
            minutes = self._as_int(remaining.get("minute"))
            seconds = self._as_int(remaining.get("second"))
            next_entries = runtime.next_entries or []
            next_title = ""
            if next_entries:
                next_title = str(next_entries[0].get("title") or next_entries[0].get("subjectId") or "")
            raw_progress = float(runtime.progress or 0.0)
            progress = raw_progress * 100 if raw_progress <= 1 else raw_progress
            title = runtime.current_title or entry.get("title") or subject.get("name") or "当前无课程"
            self._state["runtime"] = {
                "status": str(runtime.current_status or "free"),
                "title": str(title),
                "subject": str(subject.get("name") or ""),
                "remaining": f"{minutes:02d}:{seconds:02d}",
                "progress_percent": max(0.0, min(100.0, progress)),
                "next": next_title or "无",
                "error": "",
            }
        except Exception as error:
            print(f"[SevenEndpoint/CW2] runtime snapshot failed: {error}")
            self._state["runtime"] = self._initial_state()["runtime"]
            self._state["runtime"]["error"] = str(error)

    def _dispatch(self) -> None:
        if self._disposed or not self._models:
            return
        base = self._base_states()
        try:
            updates = self._rules.apply(self._state, base)
            self._last_dispatch_error = ""
        except Exception as error:
            # A bad runtime value must not freeze the last healthy component
            # state forever. Fall back to the built-in presentation instead.
            updates = base
            if self._last_dispatch_error != str(error):
                print(f"[SevenEndpoint/CW2] rule dispatch failed: {error}")
                self.notice.emit(f"联动规则执行失败，已使用默认显示：{error}")
                self._last_dispatch_error = str(error)
        for target, model in self._models.items():
            model.apply(updates[target])

    def _base_states(self) -> dict[str, dict[str, Any]]:
        bridge = self._state["bridge"]
        protection = self._state["protection"]
        scan = self._state["scan"]
        runtime = self._state["runtime"]
        online = bool(bridge["online"])

        if not self.config.enabled:
            return {
                target: {
                    "title": "SevenEndpoint 联动",
                    "value": "联动已停用",
                    "detail": "在插件设置中启用后恢复",
                    "tone": "muted",
                    "progress": 0,
                    "online": False,
                }
                for target in self._models
            }

        # "Bridge reachable" and "engine actually running" are two different
        # facts. The console answers on the bridge even while its engine is
        # off, and it then reports protectionStatus="未连接" / engine="off".
        # Painting that green was the bug behind "未连接 shows in green":
        # a green label with the word "not connected" in it reads as broken.
        engine_off = self._engine_off(protection)
        status_offline = self._status_offline(protection["status"])
        # Master switch off (console up, engine up, realtime protection paused)
        # is a deliberate state, not a fault: orange, not green, not grey.
        paused = (not engine_off) and self._status_paused(protection["status"])

        if not online:
            security_value, security_tone = "未连接", "muted"
        elif engine_off or status_offline:
            security_value, security_tone = "引擎离线", "muted"
        elif paused or self._status_abnormal(protection["status"]):
            security_value, security_tone = protection["status"], "danger"
        else:
            security_value, security_tone = protection["status"], "ok"

        scan_value = f"扫描中 {scan['percent']}%" if scan["active"] else (scan["verdict"] or "空闲")
        if not online:
            scan_value, scan_tone, scan_progress = "未连接", "muted", 0
        elif engine_off:
            scan_value, scan_tone, scan_progress = "引擎离线", "muted", 0
        else:
            scan_tone = "accent" if scan["active"] else "muted"
            scan_progress = scan["percent"]

        security_detail = (
            f"引擎 {protection['engine']} · 拦截 {protection['interceptions']} · 隔离 {protection['quarantine']}"
            if online else "等待本机 Bridge 连接"
        )
        return {
            "security": {
                "title": "SevenEndpoint 安全状态",
                "value": security_value,
                "detail": security_detail,
                "tone": security_tone,
                "progress": scan["percent"],
                "online": online,
            },
            "scan": {
                "title": "SevenEndpoint 实时扫描",
                "value": scan_value,
                "detail": (
                    f"{scan['source']} · {scan['checked']}/{scan['total']} · {scan['current']}"
                    if online else f"127.0.0.1:{bridge['port']}"
                ),
                "tone": scan_tone,
                "progress": scan_progress,
                "online": online,
            },
            "course": {
                "title": "课程联动",
                "value": runtime["title"],
                "detail": f"剩余 {runtime['remaining']} · 下一项 {runtime['next']}",
                "tone": "accent" if runtime["status"] in ("class", "preparation", "activity") else "ok",
                "progress": runtime["progress_percent"],
                "online": True,
            },
        }

    @staticmethod
    def _initial_state() -> dict[str, dict[str, Any]]:
        return {
            "bridge": {"online": False, "port": 29527, "error": ""},
            "protection": {"status": "未知", "engine": "未知", "interceptions": 0, "quarantine": 0},
            "scan": {
                "active": False, "percent": 0, "checked": 0, "total": 0,
                "threats": 0, "source": "engine", "current": "", "phase": "", "verdict": "",
            },
            "runtime": {
                "status": "free", "title": "当前无课程", "subject": "",
                "remaining": "00:00", "progress_percent": 0.0, "next": "无", "error": "",
            },
        }

    @staticmethod
    def _as_int(value: Any) -> int:
        try:
            return int(value or 0)
        except (TypeError, ValueError, OverflowError):
            return 0

    # ---- state vocabulary ---------------------------------------------------
    # The bridge answers on localhost even when the console's engine is not
    # running, so reachability alone says nothing about protection. These three
    # predicates translate the console's own status strings (zh-Hans, zh-Hant
    # and en tables) into the widget's tone vocabulary.
    _ENGINE_OFF = ("off", "", "unknown", "未知", "none", "null")

    @classmethod
    def _engine_off(cls, protection: dict[str, Any]) -> bool:
        engine = str(protection.get("engine") or "").strip().lower()
        return engine in cls._ENGINE_OFF

    @staticmethod
    def _status_offline(status: Any) -> bool:
        text = str(status or "").strip().lower()
        return any(token in text for token in (
            "未连接", "未連線", "not connected", "offline", "disconnected", "未知", "unknown",
        ))

    @staticmethod
    def _status_paused(status: Any) -> bool:
        text = str(status or "").strip().lower()
        return any(token in text for token in ("暂停", "暫停", "paused", "off"))

    @staticmethod
    def _status_abnormal(status: Any) -> bool:
        text = str(status or "").strip().lower()
        return any(token in text for token in ("异常", "異常", "abnormal", "error"))
