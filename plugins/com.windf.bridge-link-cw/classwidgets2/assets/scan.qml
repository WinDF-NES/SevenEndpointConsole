import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    text: backend ? backend.title : qsTr("SevenEndpoint 实时扫描")
    property bool scanning: backend && backend.tone === "accent"

    // Color follows `tone` only (the rule engine does not emit `online`).
    property color stateColor: {
        if (!backend) return "#8A9099"
        switch (backend.tone) {
        case "muted": return "#8A9099"
        case "danger": return "#D28B59"
        case "accent": return "#605ed2"
        default: return "#46CEA3"
        }
    }

    // Mirrors the host's eventCountdown.qml: centered row, progress bar only
    // in normal mode. No extra text line that would overflow the fixed height.
    RowLayout {
        anchors.centerIn: parent
        spacing: miniMode ? 8 : 10

        Icon {
            icon: "ic_fluent_search_20_regular"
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
                visible: !miniMode && root.scanning
                from: 0
                to: 100
                value: backend ? backend.progress : 0
                primaryColor: root.stateColor
            }
        }
    }
}
