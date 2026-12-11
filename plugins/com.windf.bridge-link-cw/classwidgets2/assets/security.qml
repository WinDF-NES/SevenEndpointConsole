import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    text: backend ? backend.title : qsTr("SevenEndpoint")

    // Semantic colors match the host's own widget palette (currentActivity).
    property color stateColor: {
        if (!backend || !backend.online) return "#8A9099"
        switch (backend.tone) {
        case "danger": return "#D28B59"
        case "accent": return "#605ed2"
        default: return "#46CEA3"
        }
    }

    RowLayout {
        anchors.centerIn: parent
        spacing: miniMode ? 6 : 10

        Icon {
            icon: "ic_fluent_shield_20_regular"
            size: miniMode ? 22 : 28
            color: root.stateColor
        }

        ColumnLayout {
            Layout.alignment: Qt.AlignVCenter
            spacing: 1

            Title {
                text: backend ? backend.value : qsTr("正在初始化")
                color: root.stateColor
            }

            Subtitle {
                visible: !miniMode && text.length > 0
                text: backend ? backend.detail : ""
            }
        }
    }
}
