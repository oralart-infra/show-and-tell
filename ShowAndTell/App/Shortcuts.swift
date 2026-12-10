import AppKit
import KeyboardShortcuts

extension KeyboardShortcuts.Name {
    /// Global hotkey: capture the front window, or dismiss the open capture.
    static let capture = Self("capture", default: .init(.two, modifiers: [.command, .shift]))
    /// Global hotkey: start recording the screen, or stop and pick frames.
    static let record = Self("record", default: .init(.r, modifiers: [.control, .option, .command]))
    /// Global hotkey: open the last 30 seconds of the screen to pick frames, when that's kept.
    static let replay = Self("replay", default: .init(.l, modifiers: [.control, .option, .command]))

    // While annotating. Changeable in Settings; only active while the overlay is open.
    static let send = Self("send", default: .init(.return, modifiers: .command))
    static let copy = Self("copy", default: .init(.c, modifiers: .command))
    static let discard = Self("discard", default: .init(.delete, modifiers: .command))
    #if DEBUG
    /// While annotating (dev build): capture the open overlay itself so Show & Tell's own UI can be annotated.
    static let captureSelf = Self("captureSelf", default: .init(.s, modifiers: [.command, .shift]))
    #endif

    /// The shortcut as symbols, like "⌘↩", or nil when it's been cleared in Settings.
    var symbols: String? {
        KeyboardShortcuts.getShortcut(for: self)?.description
    }

    /// Recording a shortcut takes it from whichever other action had it, so one key never does two things.
    func takeShortcut(_ shortcut: KeyboardShortcuts.Shortcut?) {
        guard let shortcut else { return }
        var all = [Self.capture, .record, .replay, .send, .copy, .discard]
        #if DEBUG
        all.append(.captureSelf)
        #endif
        for name in all where name != self && KeyboardShortcuts.getShortcut(for: name) == shortcut {
            KeyboardShortcuts.setShortcut(nil, for: name)
        }
    }
}
