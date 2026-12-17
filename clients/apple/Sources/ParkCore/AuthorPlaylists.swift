import Foundation

/// 队列文件沿用已发布版的格式；作品的阅读/播放位置仍只以书库为准。
public struct AuthorVideoItem: Codable, Sendable, Identifiable {
    public let id, title: String
    public let tags, authors: [String]?
}
public struct AuthorVideoList: Codable, Sendable {
    public let source, url, author: String
    public let items: [AuthorVideoItem]
    public fileprivate(set) var current: String
    public var index: Int { items.firstIndex { $0.id == current } ?? 0 }

    fileprivate func visible(_ filter: ContentFilter) -> Self? {
        guard filter.workMatch(source: source, id: "", title: "", tags: [], authors: [author]) == nil else { return nil }
        let rows = items.filter {
            filter.workMatch(source: source, id: $0.id, title: $0.title, tags: $0.tags ?? [], authors: $0.authors ?? []) == nil
        }
        guard let first = rows.first else { return nil }
        return Self(source: source, url: url, author: author, items: rows, current: rows.contains { $0.id == current } ? current : first.id)
    }
}

public struct AuthorVideoPage: Sendable {
    fileprivate let source, url: String
    fileprivate let number: Int
    fileprivate let previous: String?
    fileprivate let items: [AuthorVideoItem]
    fileprivate let hasNext: Bool
    fileprivate let cursor: String?
}

public struct AuthorPlaylistCollector: Sendable {
    public private(set) var page = 1
    public private(set) var cursor: String?
    public private(set) var complete = false
    public var count: Int { items.count }
    fileprivate var source, url: String?
    fileprivate var items: [AuthorVideoItem] = []
    private var seen: Set<String> = []
    private var cursors: Set<String> = []
    public init() {}

    public mutating func append(_ response: AuthorVideoPage) throws {
        guard !complete, response.number == page, response.previous == cursor,
              source == nil || source == response.source && url == response.url else { throw SiteReadError.malformed }
        var added = Set<String>()
        let rows = response.items.filter { !seen.contains($0.id) && added.insert($0.id).inserted }
        let next = response.cursor.flatMap { $0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? nil : $0 }
        if response.hasNext {
            if let next { guard cursors.insert(next).inserted else { throw SiteReadError.malformed } }
            else if rows.isEmpty { throw SiteReadError.malformed }
        }
        source = response.source; url = response.url; items += rows; seen.formUnion(added)
        cursor = next; complete = !response.hasNext; page += 1
    }
}

public struct AuthorPlaylistPermission: Sendable {
    fileprivate let root: URL, generation: UUID?
}

/// 所有窗口的最后一次核对、读改写与无痕变化都在同一 actor；不缓存文件副本。
actor AuthorPlaylistFiles {
    static let shared = AuthorPlaylistFiles()
    private var epochs: [URL: UUID] = [:]
    private var changing: [URL: Int] = [:]
    var activeTavernTurns: [String: UUID] = [:]
    private func folder(_ root: URL) -> URL { root.appendingPathComponent("park", isDirectory: true) }
    private func file(_ root: URL) -> URL { folder(root).appendingPathComponent("author_playlists.json") }
    private func settings(_ root: URL) throws -> String {
        do { return try String(contentsOf: folder(root).appendingPathComponent("settings.json"), encoding: .utf8) }
        catch let e as CocoaError where e.code == .fileReadNoSuchFile { return "{}" }
    }
    private func isPrivate(_ root: URL) throws -> Bool {
        struct Privacy: Decodable { let incognito: Bool? }
        return try JSONDecoder().decode(Privacy.self, from: Data(settings(root).utf8)).incognito == true
    }
    func changingPrivacy(_ root: URL, begin: Bool) {
        epochs[root] = UUID()
        if begin {activeTavernTurns=activeTavernTurns.filter{!$0.key.hasPrefix(root.path+"\u{0}library:")}}
        changing[root, default: 0] += begin ? 1 : -1
    }
    func permission(_ root: URL) throws -> AuthorPlaylistPermission {
        let epoch = epochs[root, default: UUID()]; epochs[root] = epoch
        let allowed = try changing[root, default: 0] == 0 && !isPrivate(root)
        return .init(root: root, generation: allowed ? epoch : nil)
    }
    func allows(_ root: URL, _ p: AuthorPlaylistPermission) throws -> Bool {
        try root == p.root && p.generation != nil && p.generation == epochs[root] && changing[root, default: 0] == 0 && !isPrivate(root)
    }
    func setDeleteAfterRead(_ enabled:Bool, store:ProgressStore) throws {
        try Task.checkCancellation()
        try store.savePreference(name:"deleteAfterRead",json:String(enabled))
    }
    func commitReaderTurn(_ turn:PageTurn, store:ProgressStore, root:URL, permission:AuthorPlaylistPermission,
                          request:Request) throws -> ChapterProgress {
        try Task.checkCancellation()
        guard try allows(root,permission) else { throw CancellationError() }
        guard turn.key.chapterId == turn.historyChapterId else { throw StorageError.InvalidProgress }
        struct Rule:Decodable{let deleteAfterRead:Bool?}
        let enabled=try JSONDecoder().decode(Rule.self,from:Data(settings(root).utf8)).deleteAfterRead == true
        return try store.turnReaderPage(turn:turn,deleteAfterRead:enabled,request:request)
    }
    private func read(_ root: URL) throws -> [AuthorVideoList] {
        let rows: [AuthorVideoList]
        do { rows = try JSONDecoder().decode([AuthorVideoList].self, from: Data(contentsOf: file(root))) }
        catch let e as CocoaError where e.code == .fileReadNoSuchFile { return [] }
        var keys = Set<[String]>()
        for row in rows {
            guard !row.source.isEmpty, !row.url.isEmpty, keys.insert([row.source,row.url]).inserted,
                  row.items.contains(where: { $0.id == row.current }), Set(row.items.map(\.id)).count == row.items.count,
                  row.items.allSatisfy({ !$0.id.isEmpty && !$0.title.isEmpty }) else { throw SiteReadError.malformed }
        }
        return rows
    }
    private func write(_ rows: [AuthorVideoList], to root: URL) throws {
        let data = try JSONEncoder().encode(rows)
        try Task.checkCancellation()
        try data.write(to: file(root), options: .atomic)
    }
    func visible(_ root: URL) throws -> [AuthorVideoList] {
        let filter = try ContentFilter(settingsJson: settings(root))
        return try read(root).compactMap { $0.visible(filter) }
    }
    func savePosition(_ value: MediaPosition, store: ProgressStore, root: URL, permission: AuthorPlaylistPermission,
                      request: Request) throws {
        try Task.checkCancellation()
        guard try allows(root, permission) else { return }
        do { _ = try store.savePosition(position: value, request: request) }
        catch StorageError.MissingWork {
            // 只在实际提交第一笔进度时登记作品，不能在浏览私密队列时预写书库。
            let row = try visible(root).filter { $0.source == value.key.source }
                .lazy.compactMap { $0.items.first { $0.id == value.key.workId } }.first
            guard let row else { throw StorageError.MissingWork }
            let summary = try JSONSerialization.data(withJSONObject: ["id":row.id,"title":row.title,"mediaKind":"video"])
            try Task.checkCancellation()
            _ = try store.saveWorkSummary(source: value.key.source, summary: String(decoding: summary, as: UTF8.self), favorite: nil)
            _ = try store.savePosition(position: value, request: request)
        }
    }
    func finish(_ list: AuthorVideoList, root: URL, permission: AuthorPlaylistPermission) throws -> AuthorVideoList? {
        var all = try read(root)
        let idx = all.firstIndex { $0.source == list.source && $0.url == list.url }
        var chosen = list
        if let idx, list.items.contains(where: { $0.id == all[idx].current }) { chosen.current = all[idx].current }
        guard let visible = chosen.visible(try ContentFilter(settingsJson: settings(root))) else { return nil }
        if try allows(root, permission) {
            if let idx { all[idx] = visible } else { all.append(visible) }
            try write(all, to: root)
        }
        return visible
    }
    func select(_ list: AuthorVideoList, id: String, root: URL, permission: AuthorPlaylistPermission) throws -> AuthorVideoList {
        guard var visible = list.visible(try ContentFilter(settingsJson: settings(root))),
              visible.items.contains(where: { $0.id == id }) else { throw SiteReadError.malformed }
        visible.current = id
        if try allows(root, permission) {
            var all = try read(root)
            if let idx = all.firstIndex(where: { $0.source == list.source && $0.url == list.url }),
               all[idx].items.contains(where: { $0.id == id }) {
                all[idx].current = id; try write(all, to: root)
            }
        }
        return visible
    }
}

public extension ProgressSession {
    func authorPlaylistPermission() async throws -> AuthorPlaylistPermission {
        try await AuthorPlaylistFiles.shared.permission(directory)
    }
    func permitsAuthorPlaylistWrite(_ p: AuthorPlaylistPermission) async throws -> Bool {
        try await AuthorPlaylistFiles.shared.allows(directory, p)
    }
    func authorPlaylists() async throws -> [AuthorVideoList] { try await AuthorPlaylistFiles.shared.visible(directory) }
    func authorVideoResume(source: String, id: String) async throws -> DetailResume? {
        try await run { store, _ in try store.detailResume(source: source, work: id) }
    }
    func authorPlaylistPage(_ library: SourceLibrary, site: InstalledSite, url: URL, page: Int,
                            cursor: String?, confirmation: ManualRead? = nil) async throws -> AuthorVideoPage {
        guard site.nativeVideo, page > 0 else { throw SiteReadError.malformed }
        var request: [String: Any] = ["page":page,"options":[String:String](),"common":[String:String]()]
        if let cursor { request["cursor"] = cursor }
        let args = try JSONSerialization.data(withJSONObject: [url.absoluteString, request])
        let raw = try await siteRead(library, site: site.key, method: .searchLink, arguments: String(decoding: args, as: UTF8.self), confirmation: confirmation)
        struct Page: Decodable { let cursor: String?; let hasNext: Bool }
        let bytes = Data(raw.utf8), result = try JSONDecoder().decode(Page.self, from: Data(raw.utf8))
        guard let body = try JSONSerialization.jsonObject(with: bytes) as? [String: Any],
              let rows = body["items"] as? [[String: Any]] else { throw SiteReadError.malformed }
        func names(_ values: [Any]) -> [String] {
            values.compactMap { ($0 as? String) ?? ($0 as? [String: Any])?["name"] as? String }
                .filter { !$0.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
        }
        let items = try rows.map { row in
            guard let id = row["id"] as? String, let title = row["title"] as? String,
                  !id.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
                  !title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { throw SiteReadError.malformed }
            var tags = [String](), authors = names(row["authors"] as? [Any] ?? [])
            authors += [row["author"], row["uploader"]].compactMap { $0 as? String }
            for key in ["tags", "tagGroups"] {
                for tag in row[key] as? [Any] ?? [] {
                    if let group = tag as? [String: Any] {
                        let ns = group["namespace"] as? String ?? ""
                        let entries = names(group["tags"] as? [Any] ?? [group])
                        tags += entries.map { ns.isEmpty ? $0 : ns + ":" + $0 }
                        if key == "tagGroups", ["artist","author","group"].contains(ns) { authors += entries }
                    } else { tags += names([tag]) }
                }
            }
            func unique(_ values: [String]) -> [String]? {
                var seen = Set<String>()
                let result = values.filter { !$0.isEmpty && seen.insert($0).inserted }
                return result.isEmpty ? nil : result
            }
            return AuthorVideoItem(id: id, title: title, tags: unique(tags), authors: unique(authors))
        }
        return AuthorVideoPage(source: site.key, url: url.absoluteString, number: page, previous: cursor, items: items, hasNext: result.hasNext, cursor: result.cursor)
    }
    func finishAuthorPlaylist(_ collector: AuthorPlaylistCollector, source: String, url: URL, author: String,
                              permission: AuthorPlaylistPermission) async throws -> AuthorVideoList? {
        try Task.checkCancellation()
        guard collector.complete, collector.source == source, collector.url == url.absoluteString else { throw SiteReadError.malformed }
        guard let first = collector.items.first else { return nil }
        return try await AuthorPlaylistFiles.shared.finish(.init(source: source, url: url.absoluteString, author: author,
                  items: collector.items, current: first.id), root: directory, permission: permission)
    }
    func selectAuthorVideo(_ list: AuthorVideoList, id: String, permission: AuthorPlaylistPermission) async throws -> AuthorVideoList {
        try Task.checkCancellation()
        return try await AuthorPlaylistFiles.shared.select(list, id: id, root: directory, permission: permission)
    }
}
