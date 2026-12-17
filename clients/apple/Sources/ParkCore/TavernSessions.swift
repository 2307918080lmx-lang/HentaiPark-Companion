import Foundation

public struct TavernConversation: Decodable, Sendable {
    public struct Message: Decodable, Sendable { public let role, content: String; public let name: String? }
    public let id, title: String
    public let resourceUid:String
    public let speaker:String?
    public let messages: [Message]
    public let alternatives:[String:[Message]]?
    public let inputDraft, notes, memory, persona, tags, parentId: String?
    var original = ""
    public var summaryInput:String{
        ([memory ?? ""]+messages.map{ m in (m.name.flatMap{$0.isEmpty ? nil : $0} ?? m.role)+": "+m.content }).joined(separator:"\n")
    }
    private enum CodingKeys: CodingKey { case id,title,messages,alternatives,inputDraft,notes,memory,persona,tags,parentId,resourceUid,speaker }
    static func snapshot(_ raw: String) throws -> Self {
        var model = try JSONDecoder().decode(Self.self, from:Data(raw.utf8))
        model.original = raw
        return model
    }
}
public enum TavernMessageChange: Sendable { case edit(String), deleteFromHere, rollbackHere }
public struct TavernBranchRow:Identifiable,Sendable {
    public let entry:TavernEntry,depth:Int
    public var id:String{entry.id}
}
/// 与 Android 已发布规则相同：根/失父者先行；环、重入和旧档孤项仍各出现一次。
public func orderedTavernSessions(_ entries:[TavernEntry],tree:Bool)->[TavernBranchRow] {
    let all=entries.filter{$0.kind=="session"}
    if !tree{return all.map{TavernBranchRow(entry:$0,depth:0)}}
    let ids=Set(all.map(\.id)),children=Dictionary(grouping:all,by:{$0.parentId ?? ""})
    let roots=all.filter{$0.parentId.map{!ids.contains($0)} ?? true}
    var visited=Set<String>(),rows:[TavernBranchRow]=[]
    for first in roots+all where !visited.contains(first.id) {
        var stack=[TavernBranchRow(entry:first,depth:0)]
        while let row=stack.popLast(){
            guard visited.insert(row.id).inserted else{continue};rows.append(row)
            for child in (children[row.id] ?? []).reversed(){stack.append(TavernBranchRow(entry:child,depth:row.depth+1))}
        }
    }
    return rows
}
/// 原生会话对象绑定独立会话 ID；无痕句柄只在内存。离开应用后不缓存消息。
public struct LocalTavernSession: Sendable {
    let chat: TavernChat
    let directory: URL
    fileprivate let permission: AuthorPlaylistPermission
    public let isPrivate: Bool

    public func document() throws -> TavernConversation {
        try TavernConversation.snapshot(chat.document())
    }
}

extension AuthorPlaylistFiles {
    func tavernOperation<T: Sendable>(_ session: LocalTavernSession, operation: @Sendable () throws -> T) throws -> T {
        try Task.checkCancellation()
        if !session.isPrivate, try !allows(session.directory, session.permission) { throw StorageError.Conflict }
        return try operation()
    }
}

public extension ProgressSession {
    /// 仅从现存的酒馆历史行恢复；不把角色卡 ID 当会话、不创建新会话。
    func resumeTavernHistory(id:String,incognito:Bool)async throws->LocalTavernSession{
        guard !incognito,!id.isEmpty else{throw StorageError.Conflict}
        let p=try await authorPlaylistPermission(),root=directory
        let store:ProgressStore=try await run{store,_ in store}
        return try await AuthorPlaylistFiles.shared.resumeTavernHistory(id,store:store,root:root,permission:p)
    }
    func localTavernSession(id: String, new: Bool, incognito: Bool) async throws -> LocalTavernSession {
        let p = try await authorPlaylistPermission()
        let privateMode = try await permitsAuthorPlaylistWrite(p) == false || incognito
        let root = directory
        // 创建非无痕会话会立即落盘；和隐私状态更改串行，而不是先通过检查再异步创建。
        let store: ProgressStore = try await run { store, _ in store }
        return try await AuthorPlaylistFiles.shared.openTavern(id, new: new, privateMode: privateMode, store: store, directory: root, permission: p)
    }
    func updateTavernInput(_ session: LocalTavernSession, text: String, previous: String) async throws -> TavernConversation {
        try await changeTavern(session, fields: ["action":"input","text":text,"expected":previous])
    }
    func summarizeTavern(_ library:SourceLibrary,endpoint:String,session:LocalTavernSession,snapshot:TavernConversation)async throws->String{
        let visible=snapshot.summaryInput
        guard directory==session.directory,!visible.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty,visible.utf8.count<=256*1024 else{throw StorageError.Conflict}
        try await AuthorPlaylistFiles.shared.tavernOperation(session){
            let live=try session.document()
            guard live.id==snapshot.id,live.summaryInput==visible else{throw StorageError.Conflict}
        }
        return try await receiveTavern(library,endpoint:endpoint,messages:[
            ["role":"system","content":"Summarize established events, characters, relationships and unresolved goals into concise story memory. Do not invent events."],
            ["role":"user","content":visible]])
    }
    func applyTavernSummary(_ value:String,session:LocalTavernSession,snapshot:TavernConversation)async throws->TavernConversation{
        guard directory==session.directory,!value.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty,value.utf8.count<=256*1024 else{throw StorageError.Conflict}
        let operation=String(decoding:try JSONEncoder().encode(["action":"details","memory":value]),as:UTF8.self)
        return try await AuthorPlaylistFiles.shared.tavernOperation(session){
            let live=try session.document()
            guard live.id==snapshot.id,live.summaryInput==snapshot.summaryInput else{throw StorageError.Conflict}
            return try TavernConversation.snapshot(session.chat.change(operation:operation))
        }
    }
    func renameTavernSession(_ session: LocalTavernSession, title: String) async throws -> TavernConversation {
        try await changeTavern(session, fields: ["action":"rename","title":title])
    }
    func editTavernSessionDetails(_ session: LocalTavernSession, notes: String, memory: String, tags: String, persona: String) async throws -> TavernConversation {
        try await changeTavern(session, fields: ["action":"details","notes":notes,"memory":memory,"tags":tags,"persona":persona])
    }
    func selectTavernSpeaker(_ session:LocalTavernSession,resourceID:String) async throws->TavernConversation {
        let doc=try session.document()
        return try await changeTavern(session,fields:["action":"speaker","uid":resourceID==doc.resourceUid ? "" : resourceID])
    }
    private func changeTavern(_ session: LocalTavernSession, fields: [String:String]) async throws -> TavernConversation {
        guard directory == session.directory else { throw StorageError.Conflict }
        let operation = String(decoding: try JSONEncoder().encode(fields), as: UTF8.self)
        return try await AuthorPlaylistFiles.shared.tavernOperation(session) {
            try TavernConversation.snapshot(session.chat.change(operation: operation))
        }
    }
    /// 以打开菜单时的完整消息作比较，不因另一个窗口改了同下标而误删或覆盖。
    func changeTavernMessage(_ session: LocalTavernSession, from snapshot: TavernConversation, at index: Int, change: TavernMessageChange) async throws -> TavernConversation {
        guard directory == session.directory, snapshot.messages.indices.contains(index),
              let raw = try JSONSerialization.jsonObject(with:Data(snapshot.original.utf8)) as? [String:Any],
              let messages = raw["messages"] as? [[String:Any]], messages.indices.contains(index) else { throw StorageError.Conflict }
        var fields: [String:Any] = ["index":index,"expected":messages[index]]
        switch change {
        case .edit(let text):
            guard !text.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty else { throw StorageError.Conflict }
            fields["action"]="editMessage";fields["text"]=text
        case .deleteFromHere: fields["action"]="truncate";fields["keep"]=false
        case .rollbackHere: fields["action"]="truncate";fields["keep"]=true
        }
        let operation=String(decoding:try JSONSerialization.data(withJSONObject:fields),as:UTF8.self)
        return try await AuthorPlaylistFiles.shared.tavernOperation(session) {
            guard try session.document().id == snapshot.id else { throw StorageError.Conflict }
            return try TavernConversation.snapshot(session.chat.change(operation:operation))
        }
    }
    func branchTavernSession(_ session: LocalTavernSession, at index: Int) async throws -> LocalTavernSession {
        guard directory == session.directory, let i = UInt32(exactly: index) else { throw StorageError.Conflict }
        return try await AuthorPlaylistFiles.shared.tavernOperation(session) {
            LocalTavernSession(chat: try session.chat.branch(index: i),directory: session.directory,permission: session.permission,isPrivate: session.isPrivate)
        }
    }
    func cycleTavernAlternative(_ session:LocalTavernSession,from snapshot:TavernConversation,at index:Int) async throws -> TavernConversation {
        guard directory==session.directory,!(snapshot.alternatives?[String(index)]?.isEmpty ?? true) else {throw StorageError.Conflict}
        let operation=String(decoding:try JSONSerialization.data(withJSONObject:["action":"alternative","index":index]),as:UTF8.self)
        return try await AuthorPlaylistFiles.shared.tavernOperation(session) {
            guard try session.chat.document()==snapshot.original else {throw StorageError.Conflict}
            return try TavernConversation.snapshot(session.chat.change(operation:operation))
        }
    }
    func exportTavernSession(_ session: LocalTavernSession) async throws -> Data {
        guard directory == session.directory else { throw StorageError.Conflict }
        return try await AuthorPlaylistFiles.shared.tavernOperation(session) { try session.chat.exportSession() }
    }
    func deleteTavernSession(_ session: LocalTavernSession) async throws {
        guard directory == session.directory, !session.isPrivate else { throw StorageError.Conflict }
        let store: ProgressStore = try await run { store, _ in store }
        try await AuthorPlaylistFiles.shared.tavernOperation(session) {
            try store.deleteTavernSession(id: session.document().id)
        }
    }
    func importTavernSessionFile(_ file:URL, permission:AuthorPlaylistPermission) async throws {
        let limit = 32*1024*1024 // 与 import_tavern_file 的资源上限一致。
        let bytes:Data = try await run { _,_ in
            #if os(macOS) || os(iOS)
            let scoped=file.startAccessingSecurityScopedResource()
            defer { if scoped { file.stopAccessingSecurityScopedResource() } }
            #endif
            let info=try file.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileSizeKey])
            guard info.isRegularFile == true,info.isSymbolicLink != true,(info.fileSize ?? Int.max)<=limit else { throw StorageError.InvalidTavernResource }
            let handle=try FileHandle(forReadingFrom:file);defer {try? handle.close()}
            let bytes=try handle.read(upToCount:limit+1) ?? Data()
            guard bytes.count<=limit, let data=try JSONSerialization.jsonObject(with:bytes) as? [String:Any],
                  data["resources"] is [Any],data["sessions"] is [Any] else { throw StorageError.InvalidTavernResource }
            return bytes
        }
        let store:ProgressStore=try await run { store,_ in store }
        try await AuthorPlaylistFiles.shared.importTavern(bytes,to:store,root:directory,permission:permission)
    }
}

extension AuthorPlaylistFiles {
    fileprivate func importTavern(_ bytes:Data,to store:ProgressStore,root:URL,permission:AuthorPlaylistPermission) throws {
        try Task.checkCancellation()
        guard try allows(root,permission) else {throw StorageError.Conflict}
        try store.importTavernFile(bytes:bytes)
    }
    fileprivate func resumeTavernHistory(_ id:String,store:ProgressStore,root:URL,permission:AuthorPlaylistPermission)throws->LocalTavernSession{
        guard try allows(root,permission),try store.historyPositions().contains(where:{$0.source=="tavern-session" && $0.work==id}) else{throw StorageError.Conflict}
        return try openTavern(id,new:false,privateMode:false,store:store,directory:root,permission:permission)
    }
    fileprivate func openTavern(_ id: String, new: Bool, privateMode: Bool, store: ProgressStore,
                        directory: URL, permission: AuthorPlaylistPermission) throws -> LocalTavernSession {
        try Task.checkCancellation()
        if !privateMode, try !allows(directory, permission) { throw StorageError.Conflict }
        let chat = try new ? store.createTavernChat(uid: id, private: privateMode) : store.openTavernChat(id: id, private: privateMode)
        return LocalTavernSession(chat: chat, directory: directory, permission: permission, isPrivate: privateMode)
    }
}
