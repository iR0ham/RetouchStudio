import AppKit
import SwiftUI

/// The small informational panels: About and Help. They are plain AppKit
/// windows hosting SwiftUI content, so they open from the app menu even when
/// the editor window is closed.
@MainActor
final class InfoWindows {

    static let shared = InfoWindows()

    private var windows: [String: NSWindow] = [:]
    /// The language each panel was built in. The hosted content is a snapshot,
    /// so a panel left over from the other language has to be rebuilt rather
    /// than merely brought forward.
    private var builtIn: [String: AppLanguage] = [:]

    func showAbout() {
        let s = L10n.current
        show(id: "about", title: s.aboutTitle, size: NSSize(width: 420, height: 640)) {
            AboutView()
        }
    }

    func showHelp() {
        let s = L10n.current
        show(id: "help", title: s.helpTitle, size: NSSize(width: 560, height: 640)) {
            HelpView()
        }
    }

    func showTutorial() {
        let copy = TutorialCopy.current
        show(id: "tutorial", title: copy.windowTitle, size: NSSize(width: 980, height: 720)) {
            TutorialView()
        }
    }

    /// Settings is hosted the same way the other panels are. A SwiftUI
    /// `Settings` scene carries a system title in the system language, which
    /// ignores the app's own language switch; an app-owned window and menu item
    /// let both say the table's word for it.
    func showSettings(model: EditorModel) {
        show(id: "settings", title: model.s.settingsWindowTitle, size: NSSize(width: 470, height: 560)) {
            SettingsView(model: model)
        }
    }

    /// A language switch in the menu reaches the editor instantly, but the
    /// panels hold a snapshot, so they have to be rebuilt by hand. Settings
    /// observes the model itself, so it relocalises in place.
    func relocaliseOpenPanels() {
        if windows["about"] != nil { showAbout() }
        if windows["help"] != nil { showHelp() }
        if windows["tutorial"] != nil { showTutorial() }
    }

    private func show<V: View>(id: String,
                               title: String,
                               size: NSSize,
                               @ViewBuilder content: () -> V) {
        if let existing = windows[id] {
            if builtIn[id] != AppLanguage.current {
                existing.title = title
                existing.contentView = NSHostingView(rootView: localised(content()))
                builtIn[id] = AppLanguage.current
            }
            existing.makeKeyAndOrderFront(nil)
            NSApp.activate(ignoringOtherApps: true)
            return
        }

        let window = NSWindow(
            contentRect: NSRect(origin: .zero, size: size),
            styleMask: [.titled, .closable, .fullSizeContentView],
            backing: .buffered,
            defer: false)
        window.title = title
        window.titleVisibility = .hidden
        window.titlebarAppearsTransparent = true
        window.backgroundColor = NSColor(Theme.background)
        window.appearance = NSAppearance(named: .darkAqua)
        window.isReleasedWhenClosed = false
        window.isMovableByWindowBackground = true
        window.standardWindowButton(.miniaturizeButton)?.isHidden = true
        window.standardWindowButton(.zoomButton)?.isHidden = true
        window.contentView = NSHostingView(rootView: localised(content()))
        window.setContentSize(size)
        window.center()
        window.makeKeyAndOrderFront(nil)
        NSApp.activate(ignoringOtherApps: true)
        windows[id] = window
        builtIn[id] = AppLanguage.current
    }

    /// The informational panels are hosted by AppKit, outside the editor's
    /// SwiftUI environment, so the direction has to be handed to them here.
    private func localised<V: View>(_ content: V) -> some View {
        content.environment(\.layoutDirection, AppLanguage.current.layoutDirection)
    }
}

// MARK: - About

/// The About panel's one-line update status, as a function the shipped view
/// calls. It was a private computed property of `AboutView`, which meant the
/// bidi-isolation rule it implements could only be tested by re-typing the
/// `String(format: …, BidiSafe.untrusted(…))` composition in the suite — a test
/// that stayed green when the isolation was deleted from the real call site.
/// Now the suite drives this function, so deleting `BidiSafe.untrusted` here
/// turns that suite red. `AboutView.updateStatus` is the only caller.
enum UpdateStatusLine {
    static func text(for phase: UpdateController.Phase, strings s: L10n) -> String? {
        switch phase {
        case .idle: return nil
        case .checking: return s.updateChecking
        case .upToDate: return s.updateUpToDate
        case .available(let plan):
            return String(format: s.updateAvailable, plan.release.version)
        case .incompatible(let reason):
            // The reason text is assembled from manifest fields — channel,
            // versions, artifact notes — so it is as untrusted as the failure
            // line below. Both are presented as one isolated run (no-op in
            // English, and invisible-control-free in both languages).
            return String(format: s.updateIncompatible, BidiSafe.untrusted(reason))
        case .failed(let message):
            return String(format: s.updateFailed, BidiSafe.untrusted(message))
        case .downloading(let version):
            return String(format: s.updateDownloading, version)
        case .readyToRelaunch(let version):
            return String(format: s.updateReady, version)
        // No reason text: a stop is not a fault, and the line must not read like one.
        // The distinct key is what makes the owner's "cancellation must be
        // distinguishable from failure in both state and user-visible message"
        // true on screen rather than only in `Phase`.
        case .cancelled: return s.updateCancelled
        }
    }
}

struct AboutView: View {
    @StateObject private var updates = UpdateController()

    private var appIcon: NSImage {
        NSApp.applicationIconImage ?? NSImage(named: NSImage.applicationIconName) ?? NSImage()
    }

    var body: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 18)

            Image(nsImage: appIcon)
                .resizable()
                .frame(width: 96, height: 96)
                .shadow(color: .black.opacity(0.35), radius: 14, y: 6)

            Text(L10n.current.appName)
                .font(Theme.Font.face(size: 22, weight: .semibold))
                .foregroundStyle(Theme.text)
                .padding(.top, 16)

            Text(L10n.current.aboutTagline)
                .font(Theme.Font.face(size: 12))
                .foregroundStyle(Theme.muted)
                .padding(.top, 3)

            Text("\(L10n.current.aboutVersion) \(DeveloperProfile.versionLine)")
                .font(Theme.Font.value)
                .foregroundStyle(Theme.faint)
                .padding(.top, 10)

            Text(L10n.current.aboutDescription)
                .font(Theme.Font.face(size: 11.5))
                .foregroundStyle(Theme.muted)
                .lineSpacing(3)
                .multilineTextAlignment(.leading)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 34)
                .padding(.top, 16)

            Hairline()
                .padding(.horizontal, 34)
                .padding(.vertical, 18)

            VStack(spacing: 8) {
                infoRow(L10n.current.aboutDeveloper, DeveloperProfile.name)
                if !DeveloperProfile.role.isEmpty {
                    infoRow(L10n.current.aboutDeveloperRole, DeveloperProfile.role)
                }
                infoRow(L10n.current.aboutCopyright,
                        "\(DeveloperProfile.copyrightLine) · \(L10n.current.aboutRights)")
            }
            .padding(.horizontal, 34)

            Text(L10n.current.aboutEngine)
                .font(Theme.Font.face(size: 10.5))
                .foregroundStyle(Theme.faint)
                .multilineTextAlignment(.center)
                .fixedSize(horizontal: false, vertical: true)
                .padding(.horizontal, 34)
                .padding(.top, 16)

            updateSection
                .padding(.top, 14)

            Spacer(minLength: 18)

            Button {
                NSApp.keyWindow?.performClose(nil)
            } label: {
                Text(L10n.current.closeButton)
                    .font(Theme.Font.button)
                    .foregroundStyle(Theme.accentInk)
                    .frame(width: 110, height: 32)
                    .background(Capsule(style: .continuous).fill(Theme.accent))
                    .contentShape(Capsule())
            }
            .buttonStyle(PressableButtonStyle(dip: 0.96))
            .keyboardShortcut(.cancelAction)
            .padding(.bottom, 22)
        }
        .frame(width: 420, height: 640)
        .background(Theme.background)
        .preferredColorScheme(.dark)
    }

    /// One button and one line: check, then install only what the signed
    /// manifest and the release key approve. The install is never forced — the
    /// relaunch is a separate click after the swap succeeded.
    @ViewBuilder
    private var updateSection: some View {
        let s = L10n.current
        VStack(spacing: 7) {
            if let status = updateStatus {
                Text(status)
                    .font(Theme.Font.face(size: 10.5))
                    .foregroundStyle(Theme.muted)
                    .multilineTextAlignment(.center)
                    .fixedSize(horizontal: false, vertical: true)
                    .padding(.horizontal, 34)
            }
            if case .readyToRelaunch = updates.phase {
                updateButton(s.updateRelaunch) { updates.relaunch() }
            } else if case .available = updates.phase {
                updateButton(s.updateInstall) { updates.installAvailableUpdate() }
            } else if case .downloading = updates.phase {
                // The only phase with a stop affordance. It is a request, not a
                // claim: `cancelInstallation()` records the stop and leaves the
                // phase alone, so the line still says "downloading" until the
                // stage gate decides between `.cancelled` and a completed
                // install. That ordering is what keeps a click that lands inside
                // the atomic swap from ever reporting a cancellation the app did
                // not perform.
                updateButton(s.updateCancel) { updates.cancelInstallation() }
            } else {
                updateButton(s.updateCheck) { updates.check() }
                    .disabled(updates.isBusy)
            }
        }
    }

    private var updateStatus: String? {
        UpdateStatusLine.text(for: updates.phase, strings: L10n.current)
    }

    private func updateButton(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(Theme.Font.face(size: 11, weight: .medium))
                .foregroundStyle(Theme.text)
                .padding(.horizontal, 14)
                .frame(height: 26)
                .background(Capsule(style: .continuous).fill(Theme.panel))
                .contentShape(Capsule())
        }
        .buttonStyle(PressableButtonStyle(dip: 0.96))
    }

    private func infoRow(_ title: String, _ value: String) -> some View {
        HStack(spacing: 8) {
            Text(title)
                .font(Theme.Font.face(size: 11))
                .foregroundStyle(Theme.faint)
            Spacer(minLength: 8)
            Text(value)
                .font(Theme.Font.face(size: 11, weight: .medium))
                .foregroundStyle(Theme.muted)
                .multilineTextAlignment(.trailing)
        }
    }
}

// MARK: - Help

struct HelpView: View {
    var body: some View {
        ScrollView(.vertical, showsIndicators: false) {
            VStack(alignment: .leading, spacing: 22) {
                header
                workflow
                shortcuts
            }
            .padding(26)
        }
        .frame(width: 560, height: 640)
        .background(Theme.background)
        .preferredColorScheme(.dark)
    }

    private var header: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 10) {
                ZStack {
                    RoundedRectangle(cornerRadius: 9, style: .continuous)
                        .fill(Theme.sky.opacity(0.14))
                        .frame(width: 32, height: 32)
                    Icon(name: "sparkles", size: 17, emphasised: true)
                        .foregroundStyle(Theme.sky)
                }
                Text(L10n.current.helpTitle)
                    .font(Theme.Font.face(size: 17, weight: .semibold))
                    .foregroundStyle(Theme.text)
            }
            Text(L10n.current.helpIntro)
                .font(Theme.Font.face(size: 12))
                .foregroundStyle(Theme.muted)
                .fixedSize(horizontal: false, vertical: true)
        }
    }

    private var workflow: some View {
        VStack(alignment: .leading, spacing: 10) {
            sectionTitle(L10n.current.helpWorkflow)
            VStack(alignment: .leading, spacing: 10) {
                ForEach(Array(L10n.current.helpWorkflowSteps.enumerated()), id: \.offset) { index, step in
                    HStack(alignment: .top, spacing: 10) {
                        Text("\(index + 1)")
                            .font(Theme.Font.face(size: 10, weight: .semibold))
                            .foregroundStyle(Theme.accentInk)
                            .frame(width: 18, height: 18)
                            .background(Circle().fill(Theme.accent))
                        Text(step)
                            .font(Theme.Font.face(size: 12))
                            .foregroundStyle(Theme.text)
                            .fixedSize(horizontal: false, vertical: true)
                    }
                }
            }
            .padding(16)
            .frame(maxWidth: .infinity, alignment: .leading)
            .background(
                RoundedRectangle(cornerRadius: Theme.Radius.control, style: .continuous)
                    .fill(Theme.panel)
            )
        }
    }

    private var shortcuts: some View {
        VStack(alignment: .leading, spacing: 10) {
            sectionTitle(L10n.current.helpShortcuts)
            VStack(spacing: 0) {
                ForEach(Array(L10n.current.helpShortcutRows.enumerated()), id: \.offset) { index, row in
                    HStack(spacing: 10) {
                        Text(row.1)
                            .font(Theme.Font.face(size: 12))
                            .foregroundStyle(Theme.text)
                        Spacer(minLength: 12)
                        Text(row.0)
                            .font(Theme.Font.value)
                            .foregroundStyle(Theme.muted)
                            .padding(.horizontal, 8)
                            .padding(.vertical, 3)
                            .background(
                                RoundedRectangle(cornerRadius: 6, style: .continuous)
                                    .fill(Theme.inset)
                            )
                    }
                    .padding(.horizontal, 14)
                    .padding(.vertical, 8)

                    if index < L10n.current.helpShortcutRows.count - 1 {
                        Hairline().padding(.leading, 14)
                    }
                }
            }
            .background(
                RoundedRectangle(cornerRadius: Theme.Radius.control, style: .continuous)
                    .fill(Theme.panel)
            )
        }
    }

    private func sectionTitle(_ text: String) -> some View {
        Text(text)
            .font(Theme.Font.section)
            .tracking(0.6)
            .foregroundStyle(Theme.faint)
            .help(text)
    }
}
