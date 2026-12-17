import Foundation

public struct AppleReverseImage: Decodable, Sendable {
    public let url: String
    public let label: String?
    public let similarity: Double?
}
private struct ReverseFact: Decodable, Sendable {
    let text: String
    init(from decoder: Decoder) throws {
        let box = try decoder.singleValueContainer()
        let value: String
        if box.decodeNil() { value = "" }
        else if let s = try? box.decode(String.self) { value = s }
        else if let n = try? box.decode(Decimal.self) { value = String(describing: n) }
        else if let b = try? box.decode(Bool.self) { value = b ? "true" : "false" }
        else if let rows = try? box.decode([Self].self) {
            value = rows.prefix(24).map(\.text).joined(separator: ", ")
        } else {
            let object = try box.decode([String: Self].self)
            value = object.keys.sorted().prefix(24).compactMap { key in object[key].map { key + ": " + $0.text } }.joined(separator: "; ")
        }
        text = String(value.prefix(512))
    }
}
public struct AppleReverseResult: Decodable, Sendable {
    public let title: String
    public let keyword, url, description: String?
    public let similarity: Double?
    public let uncertain: Bool?
    public let from, to: Double?
    private let installment: ReverseFact?
    private let metadata: [String: ReverseFact]?
    public var episode: String? { installment?.text }
    public var details: [String: String] {
        guard let metadata else { return [:] }
        return metadata.keys.sorted().prefix(48).reduce(into: [:]) { $0[$1] = metadata[$1]?.text }
    }
    private let matchedImages: [AppleReverseImage]?
    public var images: [AppleReverseImage] { matchedImages ?? [] }
    private enum CodingKeys: String, CodingKey {
        case title, keyword, url, description, similarity, uncertain, from, to
        case matchedImages = "images", installment = "episode", metadata = "details"
    }
}
public struct AppleReverseBatch: Sendable {
    fileprivate let query: ReverseQuery
    public let source: String
    public let rows: [AppleReverseResult]
    public let hasMore: Bool
    public var browserURL: URL? { query.browserUrl().flatMap(URL.init(string:)) }
}
public struct AppleReverseHistoryEntry: Decodable, Identifiable, Sendable {
    public let id, time: String
    public let sources: [String]
}

public extension ProgressSession {
    func reverseEngines(_ library: SourceLibrary) async throws -> [InstalledSite] {
        try await installedSites(library).filter(\.supportsReverseImage)
    }
    /// 选图、裁剪或更改引擎不应调用此方法；只在用户确认目标后提交。
    func submitReverseImage(_ library: SourceLibrary, source: String, png: Data) async throws -> AppleReverseBatch {
        let root = directory
        return try await run { _, request in
            let query = try library.service(directory: root, request: request).reverseImage(source: source, png: png, request: request)
            let rows = try JSONDecoder().decode([AppleReverseResult].self, from: Data(query.preview().utf8))
            return AppleReverseBatch(query: query, source: source, rows: rows, hasMore: query.hasMore())
        }
    }
    func expandReverseImage(_ batch: AppleReverseBatch) async throws -> [AppleReverseResult] {
        try await run { _, request in
            try JSONDecoder().decode([AppleReverseResult].self, from: Data(batch.query.all(request: request).utf8))
        }
    }
    func reverseHistoryEntries() async throws -> [AppleReverseHistoryEntry] {
        try await run { store, _ in
            try JSONDecoder().decode([AppleReverseHistoryEntry].self, from: Data(store.reverseHistory().entries().utf8))
        }
    }
    func reverseHistoryPicture(_ id: String) async throws -> Data {
        try await run { store, _ in try store.reverseHistory().picture(id: id) }
    }
    func rememberReverseImage(png: Data, sources: [String]) async throws {
        guard !png.isEmpty, !sources.isEmpty else { throw SiteReadError.malformed }
        let stamp = ISO8601DateFormatter().string(from: Date())
        try await run { store, _ in try store.rememberReverseImage(bytes: png, sources: sources, time: stamp) }
    }
    func removeReverseHistory(_ ids: [String]) async throws {
        guard !ids.isEmpty else { return }
        try await run { store, _ in try store.removeReverseImages(ids: ids) }
    }
}
