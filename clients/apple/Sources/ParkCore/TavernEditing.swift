import Foundation

public extension ProgressSession {
    func localTavernEntries() async throws -> [TavernEntry] {
        try await run { store, _ in try store.tavernCatalog() }
    }

    func openTavernEditor(uid: String?, kind: String, incognito: Bool) async throws -> TavernEditor {
        try await run { store, _ in try store.tavernEditor(uid: uid, kind: kind, private: incognito) }
    }

    func writeTavernDraft(key: String, content: String, previous: String?) async throws {
        try await run { store, _ in try store.writeTavernDraft(key: key, content: content, previous: previous) }
    }

    func discardTavernDraft(key: String, expected: String) async throws {
        try await run { store, _ in try store.discardTavernDraft(key: key, expected: expected) }
    }

    func localTavernVersions(uid: String) async throws -> [TavernTextRevision] {
        try await run { store, _ in try store.tavernTextRevisions(uid: uid) }
    }

    func commitTavernEditor(uid: String?, kind: String, key: String, content: String,
                            incognito: Bool, copy: Bool, previous: String?) async throws -> String {
        try await run { store, _ in
            if let uid, let previous {
                return try store.restoreTavernCard(uid: uid, kind: kind, key: key, content: content, previous: previous)
            }
            if copy, let uid {
                return try store.copyTavernCard(uid: uid, kind: kind, key: key, content: content, private: incognito)
            }
            return try store.saveTavernCard(uid: uid, kind: kind, key: key, content: content, private: incognito)
        }
    }
}
