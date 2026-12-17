import Foundation

public enum TavernTurnMode:String,Sendable {case reply,regenerate,continuation}
public enum TavernTurnStatus:String,Sendable {case complete,cancelled,error}

/// 对应一个已确认目标服务的生成。仅缓存在途内容；由调用方显式保存/重试收尾。
public final class TavernTurn:TavernOutput,@unchecked Sendable {
    public let id=UUID(),plan:String
    let key:String,model:String,endpoint:String,messages:String
    let session:LocalTavernSession
    private let lock=NSLock()
    private var output="",started=false
    init(session:LocalTavernSession,key:String,plan:String,messages:String,model:String,endpoint:String){
        self.session=session;self.key=key;self.plan=plan;self.messages=messages;self.model=model;self.endpoint=endpoint
    }
    public func delta(text:String){lock.lock();defer{lock.unlock()};output+=text}
    public var preview:String{lock.lock();defer{lock.unlock()};return output}
    fileprivate func start()throws{lock.lock();defer{lock.unlock()};guard !started else{throw StorageError.Conflict};started=true}
}

extension AuthorPlaylistFiles {
    func beginTurn(_ h:LocalTavernSession,snapshot:TavernConversation,mode:TavernTurnMode,input:String,config:String,terms:String,model:String,endpoint:String)throws->TavernTurn{
        let key=h.directory.path+"\u{0}"+(h.isPrivate ? "private:" : "library:")+snapshot.id
        try tavernOperation(h){}
        do{
            guard try h.chat.document()==snapshot.original,activeTavernTurns[key]==nil else{throw StorageError.Conflict}
            let begin=String(decoding:try JSONEncoder().encode(["action":"begin","mode":mode.rawValue,"text":input]),as:UTF8.self)
            _=try h.chat.change(operation:begin)
            do{
                let plan=try h.chat.prompt(config:config,terms:terms,mode:mode.rawValue)
                guard let obj=try JSONSerialization.jsonObject(with:Data(plan.utf8)) as? [String:Any],let items=obj["messages"] as? [[String:Any]],!items.isEmpty else{throw StorageError.InvalidTavernResource}
                let messages=String(decoding:try JSONSerialization.data(withJSONObject:items),as:UTF8.self)
                let turn=TavernTurn(session:h,key:key,plan:plan,messages:messages,model:model,endpoint:endpoint)
                activeTavernTurns[key]=turn.id;return turn
            }catch{
                _=try h.chat.change(operation:"{\"action\":\"finish\",\"text\":\"\",\"status\":\"error\"}")
                throw error
            }
        }
    }
    func checkTurn(_ turn:TavernTurn)throws{
        try tavernOperation(turn.session){}
        guard activeTavernTurns[turn.key]==turn.id else{throw StorageError.Conflict}
    }
    func changeTurn(_ turn:TavernTurn,status:TavernTurnStatus?)throws->TavernConversation{
        try checkTurn(turn)
        var fields=["action":status==nil ? "checkpoint" : "finish","text":turn.preview]
        if let status{fields["status"]=status.rawValue}
        let operation=String(decoding:try JSONEncoder().encode(fields),as:UTF8.self)
        let value=try TavernConversation.snapshot(turn.session.chat.change(operation:operation))
        if status != nil {activeTavernTurns.removeValue(forKey:turn.key)}
        return value
    }
}

public extension ProgressSession {
    func beginTavernTurn(_ library:SourceLibrary,endpoint:String,session:LocalTavernSession,snapshot:TavernConversation,mode:TavernTurnMode,input:String)async throws->TavernTurn{
        guard directory==session.directory,input.utf8.count<=256*1024 else{throw StorageError.Conflict}
        let s=try await tavernServiceSettings()
        guard !endpoint.isEmpty,s.endpoint==endpoint,!s.model.isEmpty else{throw StorageError.Conflict}
        let language=try await privacySettings().language
        let copy=try CopyCatalog(locale:language.flatMap{$0.isEmpty ? nil : $0} ?? Locale.preferredLanguages.first ?? "en",pluginJson:nil)
        let locale=copy.locale()
        guard ["ar","en","es","ja","ko","ru","zh-Hans","zh-Hant"].contains(locale) else{throw StorageError.InvalidTavernResource}
        let bytes=try Data(contentsOf:library.resources.appendingPathComponent("worldbook_terms").appendingPathComponent(locale+".json"))
        guard let pack=try JSONSerialization.jsonObject(with:bytes) as? [String:Any],pack["locale"] as? String==locale,let words=pack["terms"] as? [String:Any] else{throw StorageError.InvalidTavernResource}
        let termJSON=String(decoding:try JSONSerialization.data(withJSONObject:words),as:UTF8.self)
        let config:[String:Any]=["systemPrompt":s.prompt.isEmpty ? copy.text(key:"生成的所有内容请使用简体中文回复。",params:[:]) : s.prompt,"maxTokens":s.maxTokens,"contextTokens":s.contextTokens]
        let configJSON=String(decoding:try JSONSerialization.data(withJSONObject:config),as:UTF8.self)
        return try await AuthorPlaylistFiles.shared.beginTurn(session,snapshot:snapshot,mode:mode,input:input,config:configJSON,terms:termJSON,model:s.model,endpoint:endpoint)
    }
    func streamTavernTurn(_ turn:TavernTurn,library:SourceLibrary)async throws{
        guard directory==turn.session.directory else{throw StorageError.Conflict}
        try await AuthorPlaylistFiles.shared.checkTurn(turn)
        try turn.start()
        let (base,key,model,temp,tokens)=try await LocalTavernServices.shared.generation(directory,shown:turn.endpoint)
        guard model==turn.model else{throw StorageError.Conflict}
        let root=directory
        try await run {_,r in try library.service(directory:root,request:r).generateTavern(base:base,model:model,key:key,messages:turn.messages,temperature:temp,maxTokens:tokens,request:r,output:turn)}
        guard !turn.preview.isEmpty else{throw StorageError.InvalidTavernResource}
    }
    func checkpointTavernTurn(_ turn:TavernTurn)async throws{
        guard directory==turn.session.directory else{throw StorageError.Conflict}
        _=try await AuthorPlaylistFiles.shared.changeTurn(turn,status:nil)
    }
    func finishTavernTurn(_ turn:TavernTurn,status:TavernTurnStatus)async throws->TavernConversation{
        guard directory==turn.session.directory else{throw StorageError.Conflict}
        return try await AuthorPlaylistFiles.shared.changeTurn(turn,status:status)
    }
}
