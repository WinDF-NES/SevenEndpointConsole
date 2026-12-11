import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    text: backend ? backend.title : qsTr("课程联动")
    property bool inClass: backend && backend.tone === "accent"

    property color stateColor: {
        if (!backend) return "#8A9099"
        switch (backend.tone) {
        case "muted": return "#8A9099"
        case "danger": return "#D28B59"
        case "accent": return "#605ed2"
        default: return "#46CEA3"
        }
    }

    RowLayout {
        anchors.centerIn: parent
        spacing: miniMode ? 8 : 10

        Icon {
            icon: "ic_fluent_book_20_regular"
            size: miniMode ? 22 : 28
            color: root.stateColor
        }

        ColumnLayout {
            Layout.alignment: Qt.AlignVCenter
            spacing: 0

            Title {
                text: backend ? backend.value : qsTr("正在初始化")
                color: root.stateColor
            }

            ProgressBar {
                Layout.fillWidth: true
                Layout.preferredWidth: 120
                visible: !miniMode && root.inClass
                from: 0
                to: 100
                value: backend ? backend.progress : 0
                primaryColor: root.stateColor
            }
        }
    }
}
