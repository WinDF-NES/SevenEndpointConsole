import QtQuick
import QtQuick.Controls
import QtQuick.Layouts
import RinUI
import ClassWidgets.Theme

Widget {
    id: root
    // Native subtitle row (Widget.text) + a single centered value line —
    // the same structure as the host's built-in currentActivity.qml.
    text: backend ? backend.title : qsTr("SevenEndpoint 安全状态")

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
        spacing: miniMode ? 8 : 10

        Icon {
            icon: "ic_fluent_shield_20_regular"
            size: miniMode ? 22 : 28
            color: root.stateColor
        }

        Title {
            text: backend ? backend.value : qsTr("正在初始化")
            color: root.stateColor
        }
    }
}
