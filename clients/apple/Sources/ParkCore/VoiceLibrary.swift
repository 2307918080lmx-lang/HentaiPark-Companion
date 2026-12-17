import Foundation

public struct VoiceNode: Decodable, Identifiable, Sendable {
  public let id: String
  public let name: String
  public let type: String
  let children: [VoiceNode]?
  let childrenComplete: Bool?
  let subtitleIds: [String]?
  public let subtitleLanguage,voiceLanguageStatus:String?
  public var playable: Bool { type == "audio" || type == "video" }

  init(id: String, name: String, type: String, subtitleIds: [String] = []) {
    self.id = id
    self.name = name
    self.type = type
    self.subtitleIds = subtitleIds
    subtitleLanguage=nil;voiceLanguageStatus=nil
    children = nil
    childrenComplete = nil
  }
}

public struct VoiceFolder: Sendable {
  public let entries: [VoiceNode]
  public let nextPage: Int?

  public func filtered(media:String,language:String,fallback:String?) -> [VoiceNode] {
    let captions=entries.filter { $0.type=="subtitle" && $0.subtitleLanguage=="zh" }
    let ids=Set(captions.map(\.id))
    let stems=Set(captions.compactMap{Self.stem($0.name,extensions:["vtt","srt","lrc"])})
    let mixed=entries.contains{$0.type=="audio"} && entries.contains{$0.type=="video"}
    return entries.filter { row in
      if row.type=="directory" {return true}
      guard media=="all" || media==row.type || (media=="mixed" && mixed && row.playable) else{return false}
      if language=="all" {return true}
      guard row.playable else{return false}
      let stem=Self.stem(row.name,extensions:["mp3","flac","wav","m4a","aac","ogg","opus","mp4","m4v","mkv","webm","m3u8"])
      let zh=row.subtitleIds?.contains(where:ids.contains)==true || stem.map(stems.contains)==true
      let status=row.voiceLanguageStatus.flatMap{$0.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty || $0=="unknown" ? nil : $0} ?? fallback
      return language == (zh ? "chineseSubtitled" : status)
    }
  }
  private static func stem(_ name:String,extensions:Set<String>) -> String? {
    guard !name.contains("/"), !name.contains("\\"), let dot=name.lastIndex(of:"."),dot>name.startIndex,
          extensions.contains(name[name.index(after:dot)...].lowercased()) else{return nil}
    return name[..<dot].lowercased()
  }

  public func subtitles(for track: VoiceNode) -> [VoiceNode] {
    let media = Self.stem(track.name, extensions: ["mp3","flac","wav","m4a","aac","ogg","opus","mp4","m4v","mkv","webm","m3u8"])
    let captions = entries.filter { $0.type == "subtitle" }
    var seen = Set<String>()
    let byId = Dictionary(uniqueKeysWithValues: captions.map { ($0.id, $0) })
    let explicit = (track.subtitleIds ?? []).compactMap { byId[$0] }
    return (explicit + captions.filter { media != nil && Self.stem($0.name, extensions: ["vtt","srt","lrc"]) == media })
      .filter { seen.insert($0.id).inserted }
  }
}

private extension SiteWork {
  func voiceEntries() -> [VoiceNode] {
    let single = singleChapterId.flatMap { $0.isEmpty ? nil : $0 } ?? "_"
    let rows = chapters.flatMap { $0.isEmpty ? nil : $0 }
      ?? [SiteWork.Chapter(id: single, title: title)]
    let tracks = rows.map { chapter in
      let fallback = voiceMediaForm == "videoOnly" ? "video" : "audio"
      let kind = voiceTrackKinds?[chapter.id] ?? fallback
      return VoiceNode(id: chapter.id, name: chapter.title ?? chapter.id,
        type: kind == "video" || kind == "audio" ? kind : fallback,
        subtitleIds: voiceSubtitles?[chapter.id] ?? [])
    }
    let items = tracks + tracks.flatMap { $0.subtitleIds ?? [] }.map { VoiceNode(id: $0, name: $0, type: "subtitle") }
    var seen = Set<String>()
    return items.filter { !$0.id.isEmpty && seen.insert($0.id).inserted }
  }
}

extension ProgressSession {
  public func voiceBackgroundEnabled() async throws -> Bool {
    struct Config:Decodable,Sendable{let voiceBackgroundPlayback:Bool?}
    return try await preferences(Config.self).voiceBackgroundPlayback ?? false
  }
  public func setVoiceBackgroundEnabled(_ value:Bool) async throws {
    try await run{store,_ in try store.savePreference(name:"voiceBackgroundPlayback",json:String(value))}
  }
  /// Stored catalog metadata only; opening the panel never re-fetches the work or changes history.
  public func storedVoiceInfo(_ key:ChapterKey) async throws -> SiteWork? {
    try await run {store,_ in
      guard let raw=try store.storedWork(source:key.source,work:key.workId),
            let object=try JSONSerialization.jsonObject(with:Data(raw.utf8)) as? [String:Any],
            object["id"] as? String == key.workId else{return nil}
      let keys:Set<String>=["id","title","authors","tags","uploaded","description"]
      let data=try JSONSerialization.data(withJSONObject:object.filter{keys.contains($0.key)})
      return try JSONDecoder().decode(SiteWork.self,from:data)
    }
  }
  public func storedVoiceFolder(_ key: ChapterKey, title: String) async throws -> VoiceFolder {
    let raw = try await run { store, _ in try store.storedWork(source: key.source, work: key.workId) }
    if let raw {
      let work = try JSONDecoder().decode(SiteWork.self, from: Data(raw.utf8))
      if work.id == key.workId, work.chapters?.contains(where: { $0.id == key.chapterId }) == true {
        return VoiceFolder(entries: work.voiceEntries(), nextPage: nil)
      }
    }
    return VoiceFolder(entries: [VoiceNode(id: key.chapterId, name: title, type: "audio")], nextPage: nil)
  }

  public func voiceFolder(
    _ library: SourceLibrary, site: String, work: SiteWork, folder: VoiceNode?,
    after previous: VoiceFolder? = nil, confirmation: ManualRead? = nil
  ) async throws -> VoiceFolder {
    let page = previous?.nextPage ?? 1
    guard previous == nil || previous?.nextPage != nil else { throw SiteReadError.malformed }
    let nodes: [VoiceNode]
    var more = false
    if let folder {
      if folder.type != "directory" {
        nodes = [folder]
      } else if let children = folder.children, folder.childrenComplete != false {
        nodes = children
      } else {
        let args: [Any] = [work.id, folder.id, ["page": page]]
        let raw = try await siteRead(library, site: site, method: .voiceDirectory,
          arguments: String(decoding: try JSONSerialization.data(withJSONObject: args), as: UTF8.self),
          confirmation: confirmation)
        struct Response: Decodable { let items: [VoiceNode]; let hasNext: Bool }
        let section = try JSONDecoder().decode(Response.self, from: Data(raw.utf8))
        guard section.items.count <= 1000 else { throw SiteReadError.malformed }
        nodes = section.items
        more = section.hasNext
      }
    } else {
      nodes = work.voiceEntries()
    }
    var entries = previous?.entries ?? []
    var seen = Set(entries.map(\.id))
    let count = entries.count
    for node in nodes {
      guard !node.id.isEmpty, !node.name.isEmpty else { throw SiteReadError.malformed }
      if seen.insert(node.id).inserted { entries.append(node) }
    }
    guard entries.count <= 10000, !more || (entries.count > count && page < 1000) else { throw SiteReadError.malformed }
    return VoiceFolder(entries: entries, nextPage: more ? page + 1 : nil)
  }

  public func selectVoiceTrack(work: SiteWork, site: String, folder: VoiceFolder, track: String, incognito: Bool) async throws -> ChapterKey {
    let tracks = folder.entries.filter(\.playable)
    guard tracks.contains(where: { $0.id == track }) else { throw SiteReadError.malformed }
    if !incognito {
      let summary: [String: Any] = [
        "id": work.id, "title": work.title, "mediaKind": "voice", "chaptersComplete": false,
        "chapters": tracks.map { ["id": $0.id, "title": $0.name] },
        "voiceTrackKinds": Dictionary(uniqueKeysWithValues: tracks.map { ($0.id, $0.type) }),
        "voiceSubtitles": Dictionary(uniqueKeysWithValues: tracks.map { ($0.id, folder.subtitles(for: $0).map(\.id)) })
      ]
      let json = String(decoding: try JSONSerialization.data(withJSONObject: summary), as: UTF8.self)
      _ = try await run { store, _ in try store.saveWorkSummary(source: site, summary: json, favorite: nil) }
    }
    return ChapterKey(source: site, workId: work.id, chapterId: track)
  }

  /// Resolves the selected node through the installed site's media policy, not a UI-supplied URL.
  public func voiceAttachment(_ library: SourceLibrary, key: ChapterKey, node: String) async throws -> Data {
    guard !key.source.isEmpty, !key.workId.isEmpty, !node.isEmpty else { throw SiteReadError.malformed }
    let root = directory
    return try await run { _, request in
      try library.service(directory: root, request: request).voiceAttachment(
        source: key.source, work: key.workId, node: node, request: request)
    }
  }

  public func voiceCues(_ library: SourceLibrary?, key: ChapterKey, node: String) async throws -> [VoiceCue] {
    guard let library else {
      return try await run { store, _ in try store.offlineSubtitles(key: key, node: node) }
    }
    let root = directory
    return try await run { _, request in
      try library.service(directory: root, request: request).voiceSubtitles(
        source: key.source, work: key.workId, node: node, request: request)
    }
  }
}

/// 核心以整秒保存播放位置。流媒体尚无时长时仍可记录已播放的秒数。
public func playbackSeconds(_ value: Double, duration: Int64? = nil) -> Int64? {
  guard value >= 0, let seconds = Int64(exactly: value.rounded(.down)) else { return nil }
  if let duration, duration > 0 { return min(seconds, duration) }
  return seconds
}
