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
            spacing: 4

            Text {
                Layout.fillWidth: true
                Layout.minimumHeight: 16
                text: backend ? backend.title : qsTr("SevenEndpoint")
                color: "#8A8A8A"
                font.pixelSize: 11
                elide: Text.ElideRight
            }
            Text {
                Layout.fillWidth: true
                Layout.minimumHeight: 22
                text: backend ? backend.value : qsTr("正在初始化")
                color: root.toneColor()
                font.pixelSize: 16
                font.bold: true
                elide: Text.ElideRight
            }
            Text {
                Layout.fillWidth: true
                Layout.minimumHeight: 16
                text: backend ? backend.detail : ""
                color: "#8A8A8A"
                font.pixelSize: 11
                elide: Text.ElideRight
            }
        }
    }
}
