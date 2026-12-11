import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
// PluginBackendBridge is injected into the QML root context by the host; do not
// import a plugin module here, as that fails on 0.6.x hosts.

FluentPage {
    id: root
    // The host registers the plugin backend under the id declared in
    // cwplugin.json. Keep the same value as the default so get_backend() works
    // even on hosts that do not inject a pluginId context property.
    property string pluginId: "com.windf.bridge-link"
    property var backend: resolveBackend()
    property bool dirty: false
    property string statusMessage: ""

    function resolveBackend() {
        if (typeof PluginBackendBridge === "undefined" || !PluginBackendBridge)
            return null
        // Try the injected id first, then the plugin id from cwplugin.json and
        // the store directory name. The first object that exposes the settings
        // API is the one we want.
        var ids = [pluginId, "com.windf.bridge-link", "com.windf.bridge-link-cw"]
        for (var i = 0; i < ids.length; i++) {
            var id = ids[i]
            if (!id) continue
            try {
                var candidate = PluginBackendBridge.get_backend(id)
                if (candidate && candidate.get_settings_json)
                    return candidate
            } catch (error) {
                // An unknown id simply yields no backend; keep probing.
            }
        }
        return null
    }

    function loadSettings() {
        if (!backend) {
            root.statusMessage = qsTr("无法连接插件后端：请重新加载 SevenEndpoint 联动插件")
            return
        }
        try {
            var config = JSON.parse(backend.get_settings_json())
            enabledSwitch.checked = !!config.enabled
            portSpinBox.value = config.bridge_port
            intervalSpinBox.value = config.poll_interval_ms
            rulesEditor.text = config.rules_json || ""
            root.dirty = false
            root.statusMessage = ""
        } catch (error) {
            root.statusMessage = qsTr("配置读取失败：") + error
        }
    }

    function saveSettings() {
        if (!backend) {
            root.statusMessage = qsTr("无法保存：插件后端未连接，请重新加载插件")
            return
        }
        var config = {
            "enabled": enabledSwitch.checked,
            "bridge_port": portSpinBox.value,
            "poll_interval_ms": intervalSpinBox.value,
            "rules_json": rulesEditor.text
        }
        try {
            backend.apply_settings_json(JSON.stringify(config))
            root.dirty = false
            root.statusMessage = qsTr("已保存并应用")
        } catch (error) {
            root.statusMessage = qsTr("保存失败：") + error
        }
    }

    function pretty(raw) {
        try {
            return JSON.stringify(JSON.parse(raw), null, 2)
        } catch (error) {
            return String(raw)
        }
    }

    function refreshNotifyDebug() {
        if (!backend) {
            notifyDebugText.text = qsTr("无法连接插件后端：请重新加载 SevenEndpoint 联动插件")
            return
        }
        try {
            notifyDebugText.text = root.pretty(backend.get_notify_debug_json())
        } catch (error) {
            notifyDebugText.text = qsTr("读取诊断失败：") + error
        }
    }

    function sendTestNotify(level) {
        if (!backend) {
            notifyDebugText.text = qsTr("无法连接插件后端：请重新加载插件")
            return
        }
        try {
            var result = JSON.parse(backend.send_test_notification(level))
            notifyDebugText.text = result.ok
                ? qsTr("推送成功 · 通道 ") + (result.channel || "-")
                : qsTr("推送失败：") + (result.error || qsTr("未知错误"))
                    + (result.init_error ? qsTr("（通道：") + result.init_error + "）" : "")
            root.refreshNotifyDebug()
        } catch (error) {
            notifyDebugText.text = qsTr("调用失败：") + error
        }
    }

    function retryNotifier() {
        if (!backend) {
            notifyDebugText.text = qsTr("无法连接插件后端：请重新加载插件")
            return
        }
        try {
            notifyDebugText.text = root.pretty(backend.retry_notifier())
        } catch (error) {
            notifyDebugText.text = qsTr("重新初始化失败：") + error
        }
    }

    onBackendChanged: if (backend) Qt.callLater(loadSettings)
    Component.onCompleted: Qt.callLater(loadSettings)

    Connections {
        target: root.backend
        function onNotice(message) { root.statusMessage = message }
    }

    ScrollView {
        anchors.fill: parent
        contentWidth: availableWidth

        ColumnLayout {
            width: parent.width
            spacing: 10

            SettingCard {
                Layout.fillWidth: true
                icon.name: "ic_fluent_link_20_regular"
                title: qsTr("启用联动")
                description: qsTr("同时控制安全状态、扫描和课程组件；停用不会删除规则。")
                Switch {
                    id: enabledSwitch
                    onCheckedChanged: root.dirty = true
                }
            }

            SettingCard {
                Layout.fillWidth: true
                icon.name: "ic_fluent_network_check_20_regular"
                title: qsTr("本机 Bridge 端口")
                description: qsTr("默认 29527，只连接 127.0.0.1，不访问外部网络。")
                SpinBox {
                    id: portSpinBox
                    from: 1024
                    to: 65535
                    onValueChanged: root.dirty = true
                }
            }

            SettingCard {
                Layout.fillWidth: true
                icon.name: "ic_fluent_timer_20_regular"
                title: qsTr("轮询间隔（毫秒）")
                description: qsTr("500–10000；运行态事件会立即更新，不受此间隔限制。")
                SpinBox {
                    id: intervalSpinBox
                    from: 500
                    to: 10000
                    stepSize: 100
                    onValueChanged: root.dirty = true
                }
            }

            SettingCard {
                Layout.fillWidth: true
                icon.name: "ic_fluent_code_20_regular"
                title: qsTr("联动规则 JSON")
                description: qsTr("每个目标按顺序采用首个命中规则；支持 all/any、eq/ne/gt/ge/lt/le/contains/in。")
            }

            Rectangle {
                Layout.fillWidth: true
                Layout.preferredHeight: 280
                color: "#202020"
                radius: 6
                border.color: "#404040"

                ScrollView {
                    anchors.fill: parent
                    anchors.margins: 8
                    TextArea {
                        id: rulesEditor
                        wrapMode: TextArea.NoWrap
                        font.family: "Consolas"
                        selectByMouse: true
                        onTextChanged: root.dirty = true
                    }
                }
            }

            RowLayout {
                Layout.fillWidth: true
                spacing: 8
                Button {
                    text: qsTr("保存并应用")
                    highlighted: true
                    enabled: root.dirty
                    onClicked: root.saveSettings()
                }
                Button {
                    text: qsTr("恢复默认规则")
                    onClicked: {
                        if (root.backend) root.backend.reset_rules()
                        root.loadSettings()
                    }
                }
                Button {
                    text: qsTr("立即刷新")
                    onClicked: if (root.backend) root.backend.refresh_now()
                }
            }

            Text {
                Layout.fillWidth: true
                wrapMode: Text.Wrap
                color: "#8A8A8A"
                text: root.statusMessage !== "" ? root.statusMessage
                                                : (root.dirty ? qsTr("有尚未应用的修改") : "")
            }

            SettingCard {
                Layout.fillWidth: true
                icon.name: "ic_fluent_alert_20_regular"
                title: qsTr("通知调试")
                description: qsTr("直接向宿主通知通道推一条消息，验证弹窗是否真的出现；失败时显示原始错误，不再静默。")
            }

            Rectangle {
                Layout.fillWidth: true
                Layout.preferredHeight: 138
                color: "#202020"
                radius: 6
                border.color: "#404040"

                ScrollView {
                    anchors.fill: parent
                    anchors.margins: 8
                    TextArea {
                        id: notifyDebugText
                        readOnly: true
                        selectByMouse: true
                        wrapMode: TextArea.Wrap
                        font.family: "Consolas"
                        font.pixelSize: 12
                        text: qsTr("点「刷新诊断」读取通知通道状态")
                    }
                }
            }

            RowLayout {
                Layout.fillWidth: true
                spacing: 8
                Button {
                    text: qsTr("刷新诊断")
                    onClicked: root.refreshNotifyDebug()
                }
                Button {
                    text: qsTr("发送信息级")
                    highlighted: true
                    onClicked: root.sendTestNotify("info")
                }
                Button {
                    text: qsTr("发送警告级")
                    onClicked: root.sendTestNotify("warning")
                }
                Button {
                    text: qsTr("重新初始化通道")
                    onClicked: root.retryNotifier()
                }
            }
        }
    }
}
