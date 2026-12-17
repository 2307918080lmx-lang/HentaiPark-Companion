import Foundation

public struct SiteChart: Sendable, Identifiable {
  public let site: InstalledSite
  public let key, label, category, section, kind, metric: String
  public let feed: String?
  let domains: [String]
  let declared: [PluginOption]
  let copy: CopyCatalog
  public var id: String { site.key + ":" + key }
  public func localized(_ label: String) -> String { copy.text(key: label, params: [:]) }

  public func owns(_ link: URL) -> Bool {
    guard let host = link.host?.lowercased(), link.scheme?.lowercased() == "https",
          link.user == nil, link.password == nil, (link.port ?? 443) == 443 else { return false }
    return domains.contains { value in
      let suffix = value.lowercased()
      return !suffix.isEmpty && (host == suffix || host.hasSuffix("." + suffix))
    }
  }

  public func workID(for row: SiteWork) -> String? {
    guard kind == "work", let feed, !feed.isEmpty, site.detail else { return nil }
    return (row.listingField("workId") as? String).flatMap { $0.isEmpty ? nil : $0 } ?? row.id
  }
}

extension SiteWork {
  public var rankingKeyword: String {
    let keyword = (listingField("keyword") as? String)?.trimmingCharacters(in: .whitespacesAndNewlines)
    return keyword.flatMap { $0.isEmpty ? nil : $0 } ?? title
  }
  public var rankingPosition: Int? { listingField("rank") as? Int }
  public var rankingWorkCount: Int? {
    guard let count = listingField("workCount") as? Int, count >= 0 else { return nil }
    return count
  }
  public var rankingLink: URL? {
    guard let link = listingField("url") as? String, let url = URL(string: link),
          url.scheme?.lowercased() == "https", url.host != nil, url.user == nil, url.password == nil else { return nil }
    return url
  }
}

public struct ChartSettings: Codable, Sendable {
  public var category, section, kind, selected: String?
  public var navigation, searchSources, detailSources: [String: String]?
  public var options: [String: [String: PluginOptionValue]]?

  public func board(in boards: [SiteChart], category newCategory: String? = nil,
                    section newSection: String? = nil, kind newKind: String? = nil) -> SiteChart? {
    guard let first = boards.first else { return nil }
    let cats = boards.filter { $0.category == (newCategory ?? category ?? "jav") }
    let rows = cats.isEmpty ? boards.filter { $0.category == first.category } : cats
    let cat = rows[0].category
    let group = [newSection, navigation?["section-" + cat], section, "market", "site"].compactMap { $0 }
      .first { value in rows.contains { $0.section == value } } ?? rows[0].section
    let within = rows.filter { $0.section == group }
    let kinds = [newKind, navigation?["kind-" + cat + "-" + group], kind, "work", "actress", "genre", "seller"]
    let type = kinds.compactMap { $0 }.first { value in within.contains { $0.kind == value } } ?? within[0].kind
    let matching = within.filter { $0.kind == type }
    let preferred = navigation?["board-" + cat + "-" + group + "-" + type] ?? selected
    return matching.first { $0.id == preferred } ?? matching.first
  }

  public func values(for board: SiteChart, definitions: [PluginOption]) -> [String: PluginOptionValue] {
    var result = [String: PluginOptionValue]()
    for option in definitions { result[option.key] = option.selection(options?[board.id]?[option.key]) }
    return result
  }

  mutating func select(_ board: SiteChart) {
    category = board.category; section = board.section; kind = board.kind; selected = board.id
    var nav = navigation ?? [:]
    nav["section-" + board.category] = board.section
    nav["kind-" + board.category + "-" + board.section] = board.kind
    nav["board-" + board.category + "-" + board.section + "-" + board.kind] = board.id
    navigation = nav
  }
}

private struct ChartPreferences: Decodable, Sendable { let rankingSelection: ChartSettings? }
private let chartWriteLock = NSLock()

extension ProgressSession {
  public func chartSettings() async throws -> ChartSettings {
    try await preferences(ChartPreferences.self).rankingSelection ?? ChartSettings()
  }

  public func rememberChart(_ board: SiteChart, values: [String: PluginOptionValue]? = nil,
                            searchSite: String? = nil, detailSite: String? = nil) async throws -> ChartSettings {
    let file = directory.appendingPathComponent("park/settings.json")
    return try await run { store, _ in
      chartWriteLock.lock()
      defer { chartWriteLock.unlock() }
      var settings: ChartSettings
      do { settings = try JSONDecoder().decode(ChartPreferences.self, from: Data(contentsOf: file)).rankingSelection ?? ChartSettings() }
      catch let error as CocoaError where error.code == .fileReadNoSuchFile { settings = ChartSettings() }
      settings.select(board)
      if let values { var map = settings.options ?? [:]; map[board.id] = values; settings.options = map }
      if let searchSite { var map = settings.searchSources ?? [:]; map[board.category] = searchSite; settings.searchSources = map }
      if let detailSite { var map = settings.detailSources ?? [:]; map[board.category] = detailSite.isEmpty ? nil : detailSite; settings.detailSources = map }
      let json = String(decoding: try JSONEncoder().encode(settings), as: UTF8.self)
      try store.savePreference(name: "rankingSelection", json: json)
      return settings
    }
  }

  public func charts(_ library: SourceLibrary, locale: String) async throws -> [SiteChart] {
    let sources = try await installedSites(library).filter(\.rankings)
    let root = directory
    return try await run { _, request in
      let service = try library.service(directory: root, request: request)
      var charts = [SiteChart]()
      for site in sources {
        let raw = try service.sourceManifest(source: site.key, request: request)
        guard let manifest = try JSONSerialization.jsonObject(with: Data(raw.utf8)) as? [String: Any],
              let rows = manifest["rankings"] as? [[String: Any]] else { throw SiteReadError.malformed }
        let words = try manifest["i18n"].map { String(decoding: try JSONSerialization.data(withJSONObject: $0), as: UTF8.self) }
        let copy = try CopyCatalog(locale: locale, pluginJson: words)
        for row in rows {
          guard let key = row["key"] as? String, !key.isEmpty,
                let category = (row["category"] as? String) ?? site.category else { throw SiteReadError.malformed }
          let section = row["section"] as? String ?? (site.rankingOnly == true ? "market" : "site")
          let kind = row["kind"] as? String ?? "work"
          guard ["market","site"].contains(section), ["work","seller","actress","genre"].contains(kind) else { continue }
          let definitions = try JSONSerialization.data(withJSONObject: row["options"] ?? [])
          let options = try JSONDecoder().decode([PluginOption].self, from: definitions)
          let label = copy.text(key: row["label"] as? String ?? key, params: [:])
          let metric = copy.text(key: row["metric"] as? String ?? "", params: [:])
          charts.append(SiteChart(site: site, key: key, label: label, category: category, section: section,
                                  kind: kind, metric: metric, feed: row["feed"] as? String, domains: manifest["domains"] as? [String] ?? [], declared: options, copy: copy))
        }
      }
      return charts
    }
  }

  public func chartOptions(_ library: SourceLibrary, chart: SiteChart, confirmation: ManualRead? = nil) async throws -> [PluginOption] {
    guard chart.declared.contains(where: { $0.dynamic == true }) else { return chart.declared }
    let args = String(decoding: try JSONEncoder().encode([chart.key]), as: UTF8.self)
    let raw = try await siteRead(library, site: chart.site.key, method: .rankingOptions, arguments: args, confirmation: confirmation)
    return try JSONDecoder().decode([PluginOption].self, from: Data(raw.utf8))
  }

  public func chartPage(_ library: SourceLibrary, chart: SiteChart, page: Int, offset: Int, cursor: String?,
                        values: [String: PluginOptionValue], confirmation: ManualRead? = nil, revealBlocked: Bool = false) async throws -> SiteWorkPage {
    var request: [String: Any] = ["page": page, "offset": offset,
      "options": try JSONSerialization.jsonObject(with: JSONEncoder().encode(values))]
    request["cursor"] = cursor
    let data = try JSONSerialization.data(withJSONObject: [chart.key, request])
    let raw = try await siteRead(library, site: chart.site.key, method: .ranking,
                                 arguments: String(decoding: data, as: UTF8.self), confirmation: confirmation)
    return try await decodeSitePage(raw, source: chart.site.key, cursor: cursor, revealBlocked: revealBlocked)
  }
}

private func normalizedChartIdentity(_ value: String) -> String {
      value.lowercased().unicodeScalars.filter {
        !CharacterSet.whitespacesAndNewlines.contains($0) && !CharacterSet.punctuationCharacters.contains($0)
      }.map(String.init).joined()
    }

extension SiteWork {
  public func matchesChartWork(_ row: SiteWork) -> Bool {
    let titleKey = normalizedChartIdentity(title), query = normalizedChartIdentity(row.rankingKeyword)
    return (!titleKey.isEmpty && titleKey == normalizedChartIdentity(row.title)) ||
      (!query.isEmpty && (normalizedChartIdentity(id) == query ||
        (listingField("code") as? String).map(normalizedChartIdentity) == query))
  }
}

public struct ChartReference: Decodable, Sendable, Identifiable {
  public let id, title: String
  public let code, description: String?
  public fileprivate(set) var originalURL:URL?
  public let imageURLs:[URL]
  fileprivate let requestedURL:URL?
  private enum Keys:String,CodingKey{case id,title,code,description,url,images}
  private struct Image:Decodable{
    let value:String
    private enum Keys:String,CodingKey{case url}
    init(from decoder:Decoder)throws{
      if let single=try? decoder.singleValueContainer().decode(String.self){value=single}
      else{value=try decoder.container(keyedBy:Keys.self).decode(String.self,forKey:.url)}
    }
  }
  fileprivate static func web(_ raw:String)throws->URL{
    guard raw.utf8.count<=16384,!raw.contains("\\"),!raw.unicodeScalars.contains(where:{CharacterSet.whitespacesAndNewlines.contains($0) || CharacterSet.controlCharacters.contains($0)}),
          let c=URLComponents(string:raw),c.scheme=="https",c.user==nil,c.password==nil,c.port==nil,let host=c.host?.lowercased(),
          host.utf8.count<=253,host.range(of:#"^(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z]{2,}$"#,options:.regularExpression) != nil,
          !host.hasSuffix(".local"),!host.hasSuffix(".localhost"),let url=c.url else{throw SiteReadError.malformed}
    return url
  }
  public init(from decoder:Decoder)throws{
    let c=try decoder.container(keyedBy:Keys.self)
    id=try c.decode(String.self,forKey:.id);title=try c.decode(String.self,forKey:.title)
    code=try c.decodeIfPresent(String.self,forKey:.code);description=try c.decodeIfPresent(String.self,forKey:.description)
    let origin=try c.decodeIfPresent(String.self,forKey:.url) ?? ""
    requestedURL=origin.isEmpty ? nil : try Self.web(origin);originalURL=nil
    let rows=try c.decodeIfPresent([Image].self,forKey:.images) ?? []
    guard rows.count<=100 else{throw SiteReadError.malformed}
    var seen=Set<URL>();imageURLs=try rows.map{try Self.web($0.value)}.filter{seen.insert($0).inserted}
  }
  public func matches(_ row: SiteWork) -> Bool {
    let name = normalizedChartIdentity(title), keyword = normalizedChartIdentity(row.rankingKeyword)
    return (!name.isEmpty && name == normalizedChartIdentity(row.title)) ||
      (!keyword.isEmpty && code.map(normalizedChartIdentity) == keyword)
  }
}

extension ProgressSession {
  public func chartDetailSites(_ library: SourceLibrary, chart: SiteChart, charts: [SiteChart]) async throws -> [InstalledSite] {
    try await installedSites(library).filter { site in
      (site.category == chart.category || charts.contains { $0.site.key == site.key && $0.category == chart.category }) &&
        ((site.metadataDetail && (site.key == chart.site.key || site.metadataSearch)) ||
          (site.rankingOnly != true && site.search == true && site.detail))
    }
  }

  public func chartReferences(_ library: SourceLibrary, site: InstalledSite, chart: SiteChart,
                              row: SiteWork, confirmation: ManualRead? = nil) async throws -> [ChartReference] {
    guard site.metadataSearch else { throw SiteReadError.malformed }
    let data = try JSONSerialization.data(withJSONObject: [row.rankingKeyword, ["category": chart.category]])
    let raw = try await siteRead(library, site: site.key, method: .metadataSearch,
                                 arguments: String(decoding: data, as: UTF8.self), confirmation: confirmation)
    return try JSONDecoder().decode([ChartReference].self, from: Data(raw.utf8))
  }

  public func chartReference(_ library: SourceLibrary, site: InstalledSite, chart: SiteChart,
                             row: SiteWork, referenceID: String, confirmation: ManualRead? = nil) async throws -> ChartReference {
    var origin: [String: String]?
    if site.key == chart.site.key && referenceID == row.id {
      var context = ["board": chart.key]
      context["url"] = row.rankingLink?.absoluteString
      origin = context
    }
    return try await referenceDetail(library, site: site, referenceID: referenceID, origin: origin, confirmation: confirmation)
  }

  public func referenceDetail(_ library: SourceLibrary, site: InstalledSite, referenceID: String,
                              origin: [String: String]? = nil, confirmation: ManualRead? = nil) async throws -> ChartReference {
    guard site.metadataDetail else { throw SiteReadError.malformed }
    var args: [Any] = [referenceID]
    if let origin { args.append(origin) }
    let data = try JSONSerialization.data(withJSONObject: args)
    let raw = try await siteRead(library, site: site.key, method: .metadataDetail,
                                 arguments: String(decoding: data, as: UTF8.self), confirmation: confirmation)
    var item = try JSONDecoder().decode(ChartReference.self, from: Data(raw.utf8))
    guard item.id == referenceID else { throw SiteReadError.malformed }
    if let url=item.requestedURL {
      let root=directory
      let manifest=try await run{_,r in try library.service(directory:root,request:r).sourceManifest(source:site.key,request:r)}
      guard let obj=try JSONSerialization.jsonObject(with:Data(manifest.utf8)) as? [String:Any],let domains=obj["domains"] as? [String],let host=url.host?.lowercased(),
            domains.contains(where:{let d=$0.lowercased();return !d.isEmpty && (host==d || host.hasSuffix("."+d))}) else{throw SiteReadError.malformed}
      item.originalURL=url
    }
    return item
  }
  public func referenceMagnets(_ library:SourceLibrary,site:InstalledSite,referenceID:String,confirmation:ManualRead?=nil)async throws->[ChartReferenceMagnet]{
    guard site.metadataMagnets,!referenceID.isEmpty else{throw SiteReadError.malformed}
    let args=String(decoding:try JSONEncoder().encode([referenceID]),as:UTF8.self)
    let raw=try await siteRead(library,site:site.key,method:.metadataMagnets,arguments:args,confirmation:confirmation)
    return try ChartReferenceMagnet.parse(raw)
  }
}
public struct ChartReferenceMagnet:Identifiable,Sendable{
  public let id,name:String
  public let url:URL
  public let info:String,tags:[String]
  static func parse(_ raw:String)throws->[Self]{
    guard let rows=try JSONSerialization.jsonObject(with:Data(raw.utf8)) as? [[String:Any]],rows.count<=500 else{throw SiteReadError.malformed}
    func text(_ obj:Any?,required:Bool=false,max:Int=4096)throws->String{
      if !required && (obj==nil || obj is NSNull){return ""}
      guard let s=obj as? String,s.utf8.count<=max,!s.unicodeScalars.contains(where:{CharacterSet.controlCharacters.contains($0) && $0.value != 10 && $0.value != 9 && $0.value != 13}) else{throw SiteReadError.malformed}
      let v=s.trimmingCharacters(in:.whitespacesAndNewlines);guard !required || !v.isEmpty else{throw SiteReadError.malformed};return v
    }
    var seen=Set<String>(),result:[Self]=[]
    for row in rows {
      let uri=try text(row["url"],required:true,max:16384),name=try text(row["name"],required:true)
      guard uri.lowercased().hasPrefix("magnet:?"),!uri.unicodeScalars.contains(where:{CharacterSet.whitespacesAndNewlines.contains($0) || CharacterSet.controlCharacters.contains($0)}),let c=URLComponents(string:uri),c.fragment==nil,let url=c.url else{throw SiteReadError.malformed}
      let topics=(c.queryItems ?? []).filter{$0.name=="xt"}
      guard topics.count==1,let xt=topics.first?.value?.uppercased(),xt.hasPrefix("URN:BTIH:") else{throw SiteReadError.malformed}
      let value=String(xt.dropFirst(9)),id:String
      if value.count==40,value.utf8.allSatisfy({(48...57).contains($0)||(65...70).contains($0)}){id=value}
      else{
        let alphabet=Array("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".utf8)
        guard value.utf8.count==32 else{throw SiteReadError.malformed}
        var buffer:UInt32=0,bits=0,hex=""
        for byte in value.utf8{
          guard let pos=alphabet.firstIndex(of:byte) else{throw SiteReadError.malformed}
          buffer=(buffer &<< 5)|UInt32(pos);bits+=5
          if bits>=8{bits-=8;hex+=String(format:"%02X",(buffer>>bits)&255)}
        }
        id=hex
      }
      let info=try ["size","date"].map{try text(row[$0])}.filter{!$0.isEmpty}.joined(separator:" · ")
      let rawTags=row["tags"] ?? NSNull();guard rawTags is NSNull || rawTags is [Any] else{throw SiteReadError.malformed}
      let values=rawTags as? [Any] ?? [];guard values.count<=100 else{throw SiteReadError.malformed}
      let tags=try values.map{try text($0,required:true)}
      if seen.insert(id).inserted {result.append(Self(id:id,name:name,url:url,info:info,tags:tags))}
    }
    return result
  }
}
