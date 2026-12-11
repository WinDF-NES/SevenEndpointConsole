import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    text: backend ? backend.title : qsTr("SevenEndpoint 安全状态")

    function toneColor() {
        if (!backend) return "#8A8A8A"
        switch (backend.tone) {
        case "danger": return "#D13438"
        case "accent": return "#605ED2"
        case "ok": return "#46CEA3"
        default: return "#8A8A8A"
        }
    }

    RowLayout {
        anchors.centerIn: parent
        width: Math.min(parent.width, 340)
        spacing: 12

        Icon {
            icon: "ic_fluent_shield_20_regular"
            size: miniMode ? 24 : 32
            color: root.toneColor()
        }

        ColumnLayout {
            Layout.fillWidth: true
            spacing: 2

            Text {
                Layout.fillWidth: true
                text: backend ? backend.title : qsTr("SevenEndpoint")
                color: "#8A8A8A"
                elide: Text.ElideRight
            }
            Title {
                Layout.fillWidth: true
                text: backend ? backend.value : qsTr("正在初始化")
                elide: Text.ElideRight
            }
            Text {
                Layout.fillWidth: true
                text: backend ? backend.detail : ""
                color: "#8A8A8A"
                elide: Text.ElideRight
            }
        }
    }
}
