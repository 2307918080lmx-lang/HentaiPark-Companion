import Foundation

public enum AppleRuleScope: Hashable, Sendable {
    case custom
    case preset(String, expanded: Bool)
}

public enum AppleRuleFlag: String, Sendable { case on, title, strong }

public enum AppleRuleChange: Sendable {
    case edit(AppleRuleScope, original: String?, term: String, aliases: [String])
    case remove(AppleRuleScope, term: String)
    case flag(String, AppleRuleFlag, Bool)
    case reset(String)
    case unblock(id: String, author: Bool)
}

public struct AppleRuleEntry: Identifiable, Sendable {
    public let id: String
    public let aliases: [String]
}

public struct AppleRuleGroup: Identifiable, Sendable {
    public let id, name: String
    public let on, title, strong: Bool
    public let ordinary, expanded: [AppleRuleEntry]
}

public struct AppleBlockedItem: Identifiable, Sendable {
    public let id, label: String
}

public struct AppleRuleList: Sendable {
    public let custom: [AppleRuleEntry]
    public let groups: [AppleRuleGroup]
    public let works, authors: [AppleBlockedItem]
    fileprivate let stamp: Data
}

public struct AppleRuleProblem: Error, Sendable {
    public let key: String
}

private enum AppleContentRules {
    struct Vocabulary: Decodable {
        struct Preset: Decodable { let id, name: String; let entries, strongEntries: [String] }
        let aliases: [[String]]
        let presets: [Preset]
    }
    static let keys = ["blockedTags","blockedTagAliases","blockPresets","blockedWorks","blockedAuthors"]
    static let transaction = NSLock()
    static func read(_ file: URL) throws -> [String:Any] {
        let data: Data
        do { data = try Data(contentsOf: file) }
        catch let e as CocoaError where e.code == .fileReadNoSuchFile { return [:] }
        guard let all = try JSONSerialization.jsonObject(with: data) as? [String:Any]
        else { throw CocoaError(.fileReadCorruptFile) }
        return all.filter { keys.contains($0.key) }
    }
    static func list(_ raw: [String:Any]) throws -> AppleRuleList {
        let vocabulary = try JSONDecoder().decode(Vocabulary.self, from: Data(blockVocabulary().utf8))
        func rows(_ terms: [String], _ aliases: [String:[String]], defaults: Bool) -> [AppleRuleEntry] {
            return terms.map { term in
                let leaf = (term.split(separator: ":",maxSplits: 1).last.map(String.init) ?? term).trimmingCharacters(in:.whitespacesAndNewlines)
                let words = defaults ? vocabulary.aliases.first(where:{ group in group.contains(where:{ $0.lowercased() == leaf.lowercased() }) }) : nil
                return AppleRuleEntry(id: term, aliases: aliases[term] ?? words?.filter { $0.lowercased() != leaf.lowercased() } ?? [])
            }
        }
        let configs = raw["blockPresets"] as? [String:[String:Any]] ?? [:]
        let groups = vocabulary.presets.map { preset -> AppleRuleGroup in
            let c = configs[preset.id] ?? [:], aliases = c["aliases"] as? [String:[String]] ?? [:]
            let strong = c["strongEntries"] as? [String] ?? preset.strongEntries
            var ordinary = c["entries"] as? [String] ?? preset.entries
            if c["strongEntries"] == nil { let known = Set(strong); ordinary.removeAll(where: known.contains) }
            return AppleRuleGroup(id: preset.id, name: preset.name, on: c["on"] as? Bool ?? false,
                title: c["title"] as? Bool ?? false,strong: c["strong"] as? Bool ?? false,
                ordinary: rows(ordinary,aliases,defaults:false),expanded: rows(strong,aliases,defaults:false))
        }
        let works = (raw["blockedWorks"] as? [String:String] ?? [:]).map { AppleBlockedItem(id:$0.key,label:$0.value) }
        let authors = (raw["blockedAuthors"] as? [String:[String:Any]] ?? [:]).map { AppleBlockedItem(id:$0.key,label:$0.value["name"] as? String ?? $0.key) }
        return AppleRuleList(custom: rows(raw["blockedTags"] as? [String] ?? [],raw["blockedTagAliases"] as? [String:[String]] ?? [:],defaults:true),groups:groups,
            works:works.sorted { ($0.label,$0.id) < ($1.label,$1.id) },authors:authors.sorted { ($0.label,$0.id) < ($1.label,$1.id) },
            stamp:try JSONSerialization.data(withJSONObject: raw,options:[.sortedKeys]))
    }
    static func patch(_ change: AppleRuleChange, raw: [String:Any], list: AppleRuleList) throws -> [String:Any] {
        let stale = AppleRuleProblem(key:"保存失败，请重试")
        var configs = raw["blockPresets"] as? [String:[String:Any]] ?? [:]
        func group(_ id:String) throws -> AppleRuleGroup {
            guard let g = list.groups.first(where:{$0.id==id}) else {throw stale};return g
        }
        func rules(_ scope:AppleRuleScope, original:String?, replacement:String?, names:[String]) throws -> [String:Any] {
            let rows, others: [AppleRuleEntry]
            var c:[String:Any] = [:]
            var aliases:[String:[String]]
            switch scope {
            case .custom: rows=list.custom;others=[];aliases=raw["blockedTagAliases"] as? [String:[String]] ?? [:]
            case let .preset(id, expanded):
                let g=try group(id);rows=expanded ? g.expanded:g.ordinary;others=expanded ? g.ordinary:g.expanded
                c=configs[id] ?? [:];aliases=c["aliases"] as? [String:[String]] ?? [:]
                c["entries"]=g.ordinary.map(\.id);c["strongEntries"]=g.expanded.map(\.id)
            }
            var terms = rows.map(\.id)
            if let original { guard terms.contains(original) else {throw stale}; aliases.removeValue(forKey: original) }
            if let replacement {
                let term = replacement.trimmingCharacters(in:.whitespacesAndNewlines)
                if let why=blockRuleError(rule:term){throw AppleRuleProblem(key:why)}
                let peers = terms.filter{$0 != original}+others.map(\.id)
                guard !peers.contains(where:{$0.lowercased()==term.lowercased()}) else {throw AppleRuleProblem(key:"该屏蔽词已存在")}
                var seen=Set<String>()
                let words=names.map{$0.trimmingCharacters(in:.whitespacesAndNewlines)}.filter{!$0.isEmpty && seen.insert($0.lowercased()).inserted}
                guard words.allSatisfy({$0.utf16.count<=256 && $0.rangeOfCharacter(from:CharacterSet(charactersIn:":*?"))==nil}) else {throw AppleRuleProblem(key:"多语言别名只能填写普通词语")}
                if let original {terms=terms.map{$0==original ? term:$0}} else {terms.append(term)}
                if original != nil || !words.isEmpty {aliases[term]=words}
            } else if let original {terms.removeAll{$0==original}} else {throw stale}
            switch scope {
            case .custom:return ["blockedTags":terms,"blockedTagAliases":aliases]
            case let .preset(id,expanded):
                c[expanded ? "strongEntries":"entries"]=terms;c["aliases"]=aliases;configs[id]=c
                return ["blockPresets":configs]
            }
        }
        switch change {
        case let .edit(scope,original,term,aliases): return try rules(scope,original:original,replacement:term,names:aliases)
        case let .remove(scope,term):return try rules(scope,original:term,replacement:nil,names:[])
        case let .flag(id,flag,on):
            _=try group(id);var c=configs[id] ?? [:];c[flag.rawValue]=on;configs[id]=c;return ["blockPresets":configs]
        case let .reset(id):
            let g=try group(id);configs[id]=["on":g.on,"title":g.title,"strong":g.strong];return ["blockPresets":configs]
        case let .unblock(id,author):
            let key=author ? "blockedAuthors":"blockedWorks";var entries=raw[key] as? [String:Any] ?? [:]
            guard entries.removeValue(forKey:id) != nil else {throw stale};return [key:entries]
        }
    }
    static func apply(_ change:AppleRuleChange, expected:Data, file:URL, store:ProgressStore)throws -> AppleRuleList {
        transaction.lock();defer{transaction.unlock()}
        let raw=try read(file), current=try list(raw)
        guard current.stamp == expected else {throw AppleRuleProblem(key:"保存失败，请重试")}
        let mutation=try patch(change,raw:raw,list:current)
        let data=try JSONSerialization.data(withJSONObject:mutation)
        try store.saveBlockRules(patch:String(decoding:data,as:UTF8.self))
        return try list(read(file))
    }
}

extension ProgressSession {
    public func contentRules() async throws -> AppleRuleList {
        let file=directory.appendingPathComponent("park/settings.json")
        return try await run { _,_ in try AppleContentRules.list(AppleContentRules.read(file)) }
    }
    public func changeContentRule(_ change:AppleRuleChange,from previous:AppleRuleList) async throws -> AppleRuleList {
        let file=directory.appendingPathComponent("park/settings.json")
        let saved=try await run {store,_ in try AppleContentRules.apply(change,expected:previous.stamp,file:file,store:store)}
        await MainActor.run {
            NotificationCenter.default.post(name:.parkHistoryChanged,object:nil)
            NotificationCenter.default.post(name:.parkHomeSiteVisibilityChanged,object:nil)
        }
        return saved
    }
}
