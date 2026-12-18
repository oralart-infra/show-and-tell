# Show & Tell: screenshot annotation for Claude Code

Point at what's wrong, say why, hand it to Claude.

![Two annotations sent to Claude as one image, with no extra prompt, fix the title and album artwork](docs/demo.gif)

Show & Tell is a macOS menu bar app for giving visual feedback to Claude Code. Press a shortcut and it captures the front window; click to drop numbered pins or drag to draw boxes, and write a note for each. Copy & Open copies the marked-up screenshot and notes as one image and brings Claude, Codex, T3 Code, or Slack to the front so you can paste it. Use the chevron beside the button to change the destination while annotating. Your choice is saved for future captures.

## Install

Download the latest `ShowAndTell-x.y.z.dmg` from [Releases](https://github.com/oralart-infra/show-and-tell/releases/latest), open it and drag Show & Tell to Applications. It updates itself.

Requires macOS 26.4. Copy & Open uses the desktop app for your chosen destination. On first launch Show & Tell asks for:

- **Screen Recording**, to capture the front window or record the screen.
- **Accessibility**, to find the front window and put the cursor in Claude's, Codex's, or T3 Code's message box.

## Use

| | |
| --- | --- |
| Capture the front window | ⇧⌘2 (change it in Settings) |
| Record the screen / stop | ⌃⌥⌘R (change it in Settings) |
| Drop a pin / draw a box | Click / drag |
| Move or resize | Drag a marker, or a box's corner handles |
| Marker size | − and + |
| Delete a marker | Select it, then ⌫ |
| Older / newer capture | , and . |
| Copy and switch to the selected app (then paste with ⌘V) | ⌘↩ |
| Copy the annotated image | ⌘C |
| Close and save | Esc, or click outside the screenshot |
| Close without saving | ⌘⌫ |

For states that only last while you hold a key or the mouse, record instead: press ⌃⌥⌘R, do it, then stop with ⌃⌥⌘R or the floating stop button. The recording opens with a timeline; drag along it or step with ← →, and keep up to six frames with Space (adding a marker keeps its frame too). Crop narrows every frame to the part that matters. Kept frames are copied as one image, in a grid, with markers numbered across them.

The last 20 captures are kept under **Recent** in the menu bar icon, recordings with their video.

The copy sound (pick one or turn it off in Settings) is from [SND](https://snd.dev)'s SND01 "sine" kit by Yasuhiro Tsuchiya.

## Build

Needs Xcode 26 and [XcodeGen](https://github.com/yonaskolb/XcodeGen).

```sh
xcodegen generate
open ShowAndTell.xcodeproj
```

Set your own team in `project.yml` (`DEVELOPMENT_TEAM`) to sign it.

`scripts/dev.sh` builds, installs and relaunches a separate **Show & Tell Dev** app, so a development copy keeps its own permissions and settings next to a release install.

## Windows

`windows/` has a Windows 11 version for pasting into T3 Code or Slack: Ctrl+Shift+2 captures the front window, Ctrl+Alt+Shift+R records the screen to pick frames from, and Ctrl+Enter copies and switches to the app chosen in Copy & Open's dropdown. Turn on Keep the last 30 seconds in Settings (in the tray icon's menu) to replay what just happened with Ctrl+Alt+Shift+L; shortcuts can be changed there too, including to the Menu key on its own. It needs the [.NET 10 SDK](https://dotnet.microsoft.com/download); build and install it with:

```powershell
powershell -ExecutionPolicy Bypass -File windows\install.ps1
```

## Releasing

One-time setup:

1. A paid Apple Developer account; Xcode creates the Developer ID certificate when exporting.
2. Store notarization credentials (use an [app-specific password](https://account.apple.com)):
   ```sh
   xcrun notarytool store-credentials snapback --apple-id <you@example.com> --team-id <TEAMID>
   ```
3. The Sparkle signing key lives in the login keychain. Back it up with `generate_keys -x <file>` (from Sparkle's `bin` folder); without it, existing installs can't verify updates.

Then commit and push with:

```sh
scripts/push.sh
```

It pushes `main`, and if there are `feat:`, `fix:` or `perf:` commits since the last release it releases them as the next patch version. For a bigger version jump, run `scripts/release.sh 1.1.0` yourself.

Releasing builds, signs, notarizes, writes the Sparkle `appcast.xml` and publishes both to a GitHub Release. Installed copies pick it up from `releases/latest/download/appcast.xml`.
