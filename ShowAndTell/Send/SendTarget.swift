import SwiftUI

/// The saved app that Copy & Open switches to.
enum SendTarget: String, CaseIterable, Identifiable {
    case claude
    case codex
    case t3Code
    case slack

    static let defaultsKey = "sendTarget"

    var id: Self { self }

    var title: String {
        switch self {
        case .claude: "Claude"
        case .codex: "Codex"
        case .t3Code: "T3 Code"
        case .slack: "Slack"
        }
    }

    var bundleID: String {
        switch self {
        case .claude: "com.anthropic.claudefordesktop"
        case .codex: "com.openai.codex"
        case .t3Code: "com.t3tools.t3code"
        case .slack: "com.tinyspeck.slackmacgap"
        }
    }

    /// The destination's accent in the toolbar and dropdown.
    var tint: Color {
        switch self {
        case .claude: Color(red: 0xD9 / 255, green: 0x77 / 255, blue: 0x57 / 255)
        case .codex: Color(red: 0x44 / 255, green: 0x62 / 255, blue: 0xFF / 255)
        case .t3Code: Color(red: 0x52 / 255, green: 0x52 / 255, blue: 0x5B / 255)
        case .slack: Color(red: 0x61 / 255, green: 0x1F / 255, blue: 0x69 / 255)
        }
    }

    /// The Copy & Open button's icon.
    var icon: some View {
        let asset: ImageResource = switch self {
        case .claude: .claudeDestination
        case .codex: .chatGPTDestination
        case .t3Code: .t3CodeDestination
        case .slack: .slackDestination
        }
        return Image(asset)
            .resizable()
            .scaledToFit()
            .frame(width: 17, height: 17)
            .accessibilityHidden(true)
    }

    static var current: SendTarget {
        UserDefaults.standard.string(forKey: defaultsKey).flatMap(SendTarget.init) ?? .claude
    }
}
