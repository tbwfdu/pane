import Foundation
import Network
import StreamProtocol

#if DEBUG
// The DEBUG harness hooks StreamClient calls upstream. The iOS client's simulator harness (mock Macs,
// scripted input and settings) is not part of Window Sill; these keep the engine's DEBUG code compiling.

enum MockCatalog {
    /// What the mock Mac sends: its top level, every menu's items by id, and how it answers.
    struct MacMenus {
        let topLevel: MacMenu
        let tree: [String: [MacMenuItem]]
        /// How long a fetch waits for its answer; nil: for ever (`timeout`).
        let fetchDelay: Double?
        let refusesChoices: Bool

        /// The answer to a kind 27, as a host sends it: at most 500 items, `more` for the rest.
        func answer(_ r: FetchMenu) -> MacMenu {
            let items = tree[r.id ?? ""] ?? []
            let sent = Array(items.prefix(500))
            return MacMenu(version: topLevel.version, answering: r.token, menu: r.id, items: sent,
                           more: items.count > sent.count ? items.count - sent.count : nil)
        }

        /// The answer to a kind 25.
        func answer(_ r: PressMenuItem) -> MacMenu {
            refusesChoices
                ? MacMenu(version: topLevel.version, answering: r.token, pressed: false, note: MacMenuState.changedNote)
                : MacMenu(version: topLevel.version, answering: r.token, pressed: true)
        }
    }

}

enum InputScript {
    static func sessionListed(_ client: StreamClient) {}
    static func refusal(endpoint: NWEndpoint?, hostVersion: String?) -> String? { nil }
}

enum SettingsScript {
    static func sessionListed(_ client: StreamClient) {}
}
#endif
