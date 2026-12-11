import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
// PluginBackendBridge is registered in the QML global context by the host;
// importing a "ClassWidgets.Plugins" module would fail on 0.6.x hosts.

FluentPage {
    id: root
    property string pluginId
    property var backend: PluginBackendBridge.get_backend(pluginId)
    property bool dirty: false

    function loadSettings() {
        if (!backend) return
        try {
            var config = JSON.parse(backend.get_settings_json())
            enabledSwitch.checked = config.enabled
            portSpinBox.value = config.bridge_port
            intervalSpinBox.value = config.poll_interval_ms
            rulesEditor.text = config.rules_json
            root.dirty = false
        } catch (error) {
            statusText.text = qsTr("配置读取失败：") + error
        }
    }

    function saveSettings() {
        if (!backend) return
        var config = {
            "enabled": enabledSwitch.checked,
            "bridge_port": portSpinBox.value,
            "poll_interval_ms": intervalSpinBox.value,
            "rules_json": rulesEditor.text
        }
        backend.apply_settings_json(JSON.stringify(config))
        root.dirty = false
    }

    onBackendChanged: if (backend) Qt.callLater(loadSettings)
    Component.onCompleted: Qt.callLater(loadSettings)

    Connections {
        target: root.backend
        function onNotice(message) { statusText.text = message }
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
                id: statusText
                Layout.fillWidth: true
                wrapMode: Text.Wrap
                color: "#8A8A8A"
                text: root.dirty ? qsTr("有尚未应用的修改") : ""
            }
        }
    }
}
