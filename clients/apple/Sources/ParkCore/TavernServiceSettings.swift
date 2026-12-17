import Foundation
#if canImport(Security)
import Security
#endif

/// 只向界面返回可编辑配置和“已有密钥”标记，不返回引用或密钥。
public struct TavernServiceSettings: Sendable {
    public var endpoint="", model="", prompt=""
    public var temperature=0.7, maxTokens=4096, contextTokens=65536
    public fileprivate(set) var hasKey=false
    public init() {}
}
struct TavernBoundSecret: Codable, Sendable { let endpoint:String;let value:String }
protocol TavernSecrets: Sendable {
    func insert(_ secret:TavernBoundSecret,id:String) throws
    func lookup(_ id:String) throws -> TavernBoundSecret?
    func remove(_ id:String) throws
}
struct AppleTavernSecrets:TavernSecrets {
    #if canImport(Security)
    private func item(_ id:String)->[String:Any] {
        [kSecClass as String:kSecClassGenericPassword,kSecAttrService as String:"com.hentaipark.tavern-api",kSecAttrAccount as String:id,kSecAttrSynchronizable as String:false]
    }
    #endif
    func insert(_ secret:TavernBoundSecret,id:String) throws {
        #if canImport(Security)
        var q=item(id);q[kSecAttrAccessible as String]=kSecAttrAccessibleWhenUnlockedThisDeviceOnly
        q[kSecValueData as String]=try JSONEncoder().encode(secret)
        guard SecItemAdd(q as CFDictionary,nil)==errSecSuccess else {throw StorageError.IoFailure}
        #else
        throw StorageError.IoFailure
        #endif
    }
    func lookup(_ id:String)throws->TavernBoundSecret? {
        #if canImport(Security)
        var q=item(id);q[kSecReturnData as String]=true;q[kSecMatchLimit as String]=kSecMatchLimitOne
        var data:CFTypeRef?
        let status=SecItemCopyMatching(q as CFDictionary,&data)
        if status==errSecItemNotFound{return nil}
        guard status==errSecSuccess,let raw=data as? Data else {throw StorageError.IoFailure}
        return try JSONDecoder().decode(TavernBoundSecret.self,from:raw)
        #else
        throw StorageError.IoFailure
        #endif
    }
    func remove(_ id:String)throws {
        #if canImport(Security)
        let s=SecItemDelete(item(id) as CFDictionary);guard s==errSecSuccess || s==errSecItemNotFound else {throw StorageError.IoFailure}
        #else
        throw StorageError.IoFailure
        #endif
    }
}
actor LocalTavernServices {
    static let shared=LocalTavernServices(vault:AppleTavernSecrets())
    let vault:any TavernSecrets
    init(vault:any TavernSecrets){self.vault=vault}
    private func path(_ root:URL)->URL {root.appendingPathComponent("park/tavern_api.json")}
    private func raw(_ root:URL)throws->[String:Any] {
        let dest=path(root)
        do {
            let m=try dest.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileSizeKey])
            guard m.isRegularFile==true,m.isSymbolicLink != true,(m.fileSize ?? Int.max)<=512*1024,
                  let obj=try JSONSerialization.jsonObject(with:Data(contentsOf:dest)) as? [String:Any] else {throw StorageError.IoFailure}
            return obj
        } catch let e as CocoaError where e.code == .fileReadNoSuchFile || e.code == .fileNoSuchFile {return [:]}
    }
    private func base(_ input:String)throws->String {
        var v=input.trimmingCharacters(in:.whitespacesAndNewlines)
        while v.last=="/" {v.removeLast()}
        guard v.utf8.count<=2048,!v.unicodeScalars.contains(where:{CharacterSet.controlCharacters.contains($0)}),
              let c=URLComponents(string:v),let host=c.host,!host.isEmpty,c.user==nil,c.password==nil,c.query==nil,c.fragment==nil,
              c.scheme=="https" || c.scheme=="http" && ["localhost","127.0.0.1","[::1]","::1"].contains(host) else {throw StorageError.Conflict}
        return v
    }
    private func validKey(_ input:String,base:String)throws->String {
        guard input.utf8.count<=4096,!input.unicodeScalars.contains(where:{CharacterSet.controlCharacters.contains($0)}) else{throw StorageError.Conflict}
        let key=input.trimmingCharacters(in:.whitespaces)
        guard key.isEmpty || base.hasPrefix("https://") else{throw StorageError.Conflict}
        return key
    }
    private func validRef(_ ref:String)->Bool {ref.hasPrefix("tavern_api_") && UUID(uuidString:String(ref.dropFirst(11))) != nil}
    // 持久配置先切换到新引用，再删除旧密钥。钥匙串锁定/拒绝时留下可重试的清理意图，不报成功。
    private func finishPending(_ r:inout [String:Any],_ root:URL)throws {
        guard let pending=r["applePendingKeyRemoval"] as? [String:String] else{return}
        guard let ref=pending["ref"],let origin=pending["base"],validRef(ref),ref != (r["secretRef"] as? String) else{throw StorageError.Conflict}
        if let owned=try vault.lookup(ref),owned.endpoint==origin {try vault.remove(ref)}
        r.removeValue(forKey:"applePendingKeyRemoval")
        try JSONSerialization.data(withJSONObject:r).write(to:path(root),options:.atomic)
    }
    func settings(_ root:URL)throws->TavernServiceSettings {
        let r=try raw(root);var o=TavernServiceSettings()
        o.endpoint=r["baseUrl"] as? String ?? "";o.model=r["model"] as? String ?? "";o.prompt=r["systemPrompt"] as? String ?? ""
        o.temperature=r["temperature"] as? Double ?? 0.7;o.maxTokens=r["maxTokens"] as? Int ?? 4096;o.contextTokens=r["contextTokens"] as? Int ?? 65536
        o.hasKey = !(r["secretRef"] as? String ?? "").isEmpty
        return o
    }
    func save(_ root:URL,_ input:TavernServiceSettings,key rawKey:String,clear:Bool)throws->TavernServiceSettings {
        try Task.checkCancellation()
        let endpoint=try base(input.endpoint),key=try validKey(rawKey,base:endpoint)
        let model=input.model.trimmingCharacters(in:.whitespacesAndNewlines)
        guard !model.isEmpty,model.count<=200,input.prompt.count<=32000,(0...2).contains(input.temperature),
              (1...32768).contains(input.maxTokens),(input.maxTokens+256...2_000_000).contains(input.contextTokens) else {throw StorageError.Conflict}
        var r=try raw(root)
        try finishPending(&r,root)
        let old=r["secretRef"] as? String ?? "",oldBase=r["baseUrl"] as? String ?? ""
        if !old.isEmpty && !validRef(old) {throw StorageError.Conflict}
        var ref=(!clear && oldBase==endpoint) ? old : ""
        if !ref.isEmpty && !endpoint.hasPrefix("https://"){throw StorageError.Conflict}
        var added=false
        if !key.isEmpty {
            ref="tavern_api_"+UUID().uuidString.lowercased()
            try vault.insert(.init(endpoint:endpoint,value:key),id:ref);added=true
        }
        do {
            try Task.checkCancellation()
            r["baseUrl"]=endpoint;r["model"]=model;r["secretRef"]=ref;r["temperature"]=input.temperature
            r["maxTokens"]=input.maxTokens;r["contextTokens"]=input.contextTokens
            if !old.isEmpty && old != ref {r["applePendingKeyRemoval"]=["ref":old,"base":oldBase]}
            r["systemPrompt"]=input.prompt.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty ? nil : input.prompt
            try JSONSerialization.data(withJSONObject:r).write(to:path(root),options:.atomic)
        } catch {if added {try? vault.remove(ref)};throw error}
        // 不删除属于另一个 endpoint 的钥匙串项；损坏或跨平台引用没有本机可删除项。
        try finishPending(&r,root)
        return try settings(root)
    }
    func access(_ root:URL,endpoint input:String,typed:String,clear:Bool)throws->(String,String) {
        try Task.checkCancellation()
        let endpoint=try base(input),key=try validKey(typed,base:endpoint)
        if !key.isEmpty {return (endpoint,key)}
        let r=try raw(root)
        guard !clear,r["baseUrl"] as? String==endpoint,let ref=r["secretRef"] as? String,!ref.isEmpty else{return(endpoint,"")}
        guard validRef(ref),endpoint.hasPrefix("https://") else{throw StorageError.Conflict}
        guard let record=try vault.lookup(ref),record.endpoint==endpoint else{throw StorageError.Conflict}
        return(endpoint,try validKey(record.value,base:endpoint))
    }
    func generation(_ root:URL,shown:String)throws->(String,String,String,Double,UInt32) {
        let s=try settings(root)
        guard !shown.isEmpty,shown==s.endpoint,!s.model.isEmpty,s.model.count<=200,(0...2).contains(s.temperature),(1...32768).contains(s.maxTokens) else {throw StorageError.Conflict}
        let (base,key)=try access(root,endpoint:shown,typed:"",clear:false)
        return (base,key,s.model,s.temperature,UInt32(s.maxTokens))
    }
}
private final class TavernFieldOutput:TavernOutput,@unchecked Sendable {
    // 输出仅供显式“应用”操作使用。
    // Rust 传输已经限制完整响应不超过8MiB。只在完整成功以后返回结果，不保存流片段。
    private let lock=NSLock();private var parts:[String]=[]
    func delta(text:String){lock.lock();parts.append(text);lock.unlock()}
    func value()->String {lock.lock();defer{lock.unlock()};return parts.joined()}
}
public struct TavernProposalDraft:Sendable {
    fileprivate let kind,base,raw:String
    public struct Row:Identifiable,Sendable {public let id,label,value:String}
    private func reviewed(_ omitted:Set<String>)throws->([Row],String) {
        let raw=try reviewTavernProposal(kind:kind,base:base,generated:raw,omitted:omitted.sorted())
        guard let model=try JSONSerialization.jsonObject(with:Data(raw.utf8)) as? [String:Any],
              let card=model["card"] as? String,let entries=model["changes"] as? [[String:Any]] else {throw StorageError.InvalidTavernResource}
        let rows=try entries.map{item -> Row in
            guard let id=item["id"] as? String,let label=item["label"] as? String,let value=item["value"] else{throw StorageError.InvalidTavernResource}
            let rendered:String
            if let text=value as? String {rendered=text}
            else {rendered=String(decoding:try JSONSerialization.data(withJSONObject:value,options:[.fragmentsAllowed,.sortedKeys]),as:UTF8.self)}
            return Row(id:id,label:label,value:rendered)
        }
        return(rows,card)
    }
    public func changes()throws->[Row]{try reviewed([]).0}
    public func apply(omitting:Set<String>,current:String)throws->String {
        guard current==base else{throw StorageError.Conflict}
        return try reviewed(omitting).1
    }
}
public extension ProgressSession {
    nonisolated static func applyingTavernField(_ text:String,path:[String],original:String,current:String)throws->String {
        guard original==current,!text.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty else{throw StorageError.Conflict}
        return try editTavernField(content:current,path:path,value:String(decoding:try JSONEncoder().encode(text),as:UTF8.self))
    }
    /// 显式请求时只发送选中字段与改写说明；不提交整个卡片、聊天、其它字段或草稿。
    func generateTavernField(_ library:SourceLibrary,endpoint:String,original:String,direction:String)async throws->String {
        guard !direction.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty,original.utf8.count<=256*1024,direction.utf8.count<=32*1024 else {throw StorageError.Conflict}
        let messages=[["role":"system","content":"Revise only the selected text according to the user's direction. Return only the revised field, in the original language."],["role":"user","content":original+"\n\n"+direction]]
        return try await receiveTavern(library,endpoint:endpoint,messages:messages)
    }
    func generateTavernOutline(_ library:SourceLibrary,endpoint:String,brief:String)async throws->String {
        guard !brief.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty,brief.utf8.count<=32*1024 else{throw StorageError.InvalidTavernResource}
        return try await receiveTavern(library,endpoint:endpoint,messages:[
            ["role":"system","content":"Create an editable world book outline with distinct trigger keywords, titles and scopes. Return only the outline in the user's language."],
            ["role":"user","content":brief]])
    }
    func proposeTavernResource(_ library:SourceLibrary,endpoint:String,kind:String,original:String,brief:String)async throws->TavernProposalDraft {
        guard ["character","lorebook"].contains(kind),!brief.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty,brief.utf8.count<=32*1024,original.utf8.count<=1024*1024,
              let resource=try JSONSerialization.jsonObject(with:Data(original.utf8)) as? [String:Any] else{throw StorageError.InvalidTavernResource}
        let user=String(decoding:try JSONSerialization.data(withJSONObject:["request":brief,"resource":resource]),as:UTF8.self)
        let output=try await receiveTavern(library,endpoint:endpoint,messages:[["role":"system","content":"Propose changes to this "+kind+" as JSON. Keep unspecified fields intact. Lore entries have keys and content."],["role":"user","content":user]])
        let proposal=TavernProposalDraft(kind:kind,base:original,raw:output);_=try proposal.changes();return proposal
    }
    internal func receiveTavern(_ library:SourceLibrary,endpoint:String,messages:[[String:String]]) async throws->String {
        let (base,key,model,temp,tokens)=try await LocalTavernServices.shared.generation(directory,shown:endpoint)
        let json=String(decoding:try JSONEncoder().encode(messages),as:UTF8.self),root=directory
        return try await run {_,request in
            let output=TavernFieldOutput()
            try library.service(directory:root,request:request).generateTavern(base:base,model:model,key:key,messages:json,temperature:temp,maxTokens:tokens,request:request,output:output)
            let result=output.value();guard !result.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty else{throw StorageError.InvalidTavernResource}
            return result
        }
    }
    func tavernServiceSettings()async throws->TavernServiceSettings {try await LocalTavernServices.shared.settings(directory)}
    func saveTavernService(_ input:TavernServiceSettings,key:String,clear:Bool)async throws->TavernServiceSettings {
        try await LocalTavernServices.shared.save(directory,input,key:key,clear:clear)
    }
    func tavernServiceModels(_ library:SourceLibrary,endpoint:String,key:String,clear:Bool)async throws->[String] {
        try await tavernServiceModels(library,endpoint:endpoint,key:key,clear:clear,local:.shared)
    }
}
extension ProgressSession {
    func tavernServiceModels(_ library:SourceLibrary,endpoint:String,key:String,clear:Bool,local:LocalTavernServices)async throws->[String] {
        let (base,secret)=try await local.access(directory,endpoint:endpoint,typed:key,clear:clear),root=directory
        return try await run {_,request in try library.service(directory:root,request:request).tavernModels(base:base,key:secret,request:request)}
    }
}
