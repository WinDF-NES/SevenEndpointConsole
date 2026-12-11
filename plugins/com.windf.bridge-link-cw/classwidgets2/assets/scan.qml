import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    text: backend ? backend.title : qsTr("SevenEndpoint 实时扫描")
    property bool scanning: backend && backend.online && backend.tone === "accent"

    function statusColor() {
        if (!backend || !backend.online) return "#8A9099"
        if (backend.tone === "danger") return "#F06A6A"
        if (scanning) return "#7C7CE8"
        return "#4CC38A"
    }

    RowLayout {
        anchors.fill: parent
        anchors.margins: miniMode ? 6 : 10
        spacing: miniMode ? 9 : 12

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
                icon: "ic_fluent_search_20_regular"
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
                text: backend ? backend.title : qsTr("SevenEndpoint 实时扫描")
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
            ProgressBar {
                Layout.fillWidth: true
                visible: !miniMode && root.scanning
                from: 0
                to: 100
                value: backend ? backend.progress : 0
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
