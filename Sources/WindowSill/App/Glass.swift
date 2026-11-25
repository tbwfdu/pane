import SwiftUI

// Liquid Glass where the system has it (macOS 26 and later), the nearest material before that. The
// toolbar, the sidebar, the inspector and sheets get glass from the system on their own; these are for
// Window Sill's own floating pieces (the link line, the clipboard chip, the Mac card, connect tiles).

extension View {
    /// A glass surface in `shape`, without a tint. `interactive` for something that answers the pointer.
    @ViewBuilder func glassSurface<S: Shape>(_ shape: S, interactive: Bool = false) -> some View {
        if #available(macOS 26, *) {
            glassEffect(interactive ? .regular.interactive() : .regular, in: shape)
        } else {
            background(.regularMaterial, in: shape)
        }
    }

    /// The glass button style, or the bordered style before glass.
    @ViewBuilder func glassButtonStyle(prominent: Bool = false) -> some View {
        if #available(macOS 26, *) {
            if prominent { buttonStyle(.glassProminent) } else { buttonStyle(.glass) }
        } else {
            if prominent { buttonStyle(.borderedProminent) } else { buttonStyle(.bordered) }
        }
    }
}

/// No toolbar backing, so what is under the toolbar shows through it. The title stays.
struct ClearToolbarBackground: ViewModifier {
    func body(content: Content) -> some View {
        if #available(macOS 15, *) {
            content.toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
        } else {
            content
        }
    }
}
