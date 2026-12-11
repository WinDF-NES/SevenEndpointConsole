import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    text: backend ? backend.title : qsTr("SevenEndpoint 安全状态")

    // Semantic status color, shared across badge, accent bar and value text.
    function statusColor() {
        if (!backend || !backend.online) return "#8A9099"
        switch (backend.tone) {
        case "danger": return "#F06A6A"
        case "accent": return "#7C7CE8"
        case "ok": return "#4CC38A"
        default: return "#4CC38A"
        }
    }

    RowLayout {
        anchors.fill: parent
        anchors.margins: miniMode ? 6 : 10
        spacing: miniMode ? 9 : 12

        // Icon inside a soft tinted rounded badge.
        Rectangle {
            Layout.preferredWidth: miniMode ? 34 : 44
            Layout.preferredHeight: miniMode ? 34 : 44
            Layout.alignment: Qt.AlignVCenter
            radius: width / 2
            color: {
                var c = root.statusColor()
                return Qt.rgba(parseInt(c.slice(1, 3), 16) / 255,
                               parseInt(c.slice(3, 5), 16) / 255,
                               parseInt(c.slice(5, 7), 16) / 255, 0.16)
            }
            Icon {
                anchors.centerIn: parent
                icon: "ic_fluent_shield_20_regular"
                size: miniMode ? 18 : 24
                color: root.statusColor()
            }
        }

        ColumnLayout {
            Layout.fillWidth: true
            Layout.alignment: Qt.AlignVCenter
            spacing: miniMode ? 1 : 3

            Text {
                Layout.fillWidth: true
                text: backend ? backend.title : qsTr("SevenEndpoint")
                color: "#8A9099"
                font.pixelSize: 10
                elide: Text.ElideRight
            }
            Text {
                Layout.fillWidth: true
                text: backend ? backend.value : qsTr("正在初始化")
                color: root.statusColor()
                font.pixelSize: miniMode ? 14 : 17
                font.bold: true
                elide: Text.ElideRight
            }
            Text {
                Layout.fillWidth: true
                visible: !miniMode && text.length > 0
                text: backend ? backend.detail : ""
                color: "#8A9099"
                font.pixelSize: 10
                elide: Text.ElideRight
            }
        }

        Rectangle {
            Layout.preferredWidth: 4
            Layout.fillHeight: true
            Layout.alignment: Qt.AlignVCenter
            radius: 2
            color: root.statusColor()
            visible: !miniMode
        }
    }
}
