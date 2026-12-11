import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    text: backend ? backend.title : qsTr("SevenEndpoint 实时扫描")

    RowLayout {
        anchors.centerIn: parent
        width: Math.min(parent.width, 360)
        spacing: 12

        Icon {
            icon: "ic_fluent_search_20_regular"
            size: miniMode ? 24 : 30
            color: backend && backend.tone === "danger" ? "#D13438" : "#605ED2"
        }

        ColumnLayout {
            Layout.fillWidth: true
            spacing: 5

            RowLayout {
                Layout.fillWidth: true
                Title {
                    Layout.fillWidth: true
                    text: backend ? backend.value : qsTr("正在初始化")
                    elide: Text.ElideRight
                }
            }
            ProgressBar {
                Layout.fillWidth: true
                from: 0
                to: 100
                value: backend ? backend.progress : 0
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
