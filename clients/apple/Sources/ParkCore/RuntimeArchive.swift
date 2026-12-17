import Foundation

/// 串行调用；仅碰 Apple 自己的固定日志段。20×5 MiB，不覆盖数据库、其他日志或链接目标。
struct AppleDigestArchive {
    static let count=20, limit=5*1024*1024
    let directory:URL
    private let fm=FileManager.default
    init(_ root:URL) {directory=root.appendingPathComponent("park/apple-runtime",isDirectory:true)}
    func file(_ i:Int)->URL {directory.appendingPathComponent(i==0 ? "runtime.log" : "runtime.log.\(i)")}
    private func attributes(_ url:URL) throws -> [FileAttributeKey:Any]? {
        do {return try fm.attributesOfItem(atPath:url.path)}
        catch let e as CocoaError where e.code == .fileReadNoSuchFile || e.code == .fileNoSuchFile {return nil}
    }
    private func ensure(_ create:Bool) throws -> Bool {
        if let a=try attributes(directory) {
            guard a[.type] as? FileAttributeType == .typeDirectory else {throw CocoaError(.fileReadCorruptFile)}
            return true
        }
        if create {try fm.createDirectory(at:directory,withIntermediateDirectories:false)}
        return create
    }
    private func size(_ i:Int) throws -> Int? {
        guard let a=try attributes(file(i)) else {return nil}
        guard a[.type] as? FileAttributeType == .typeRegular, (a[.referenceCount] as? NSNumber)?.intValue ?? 1 == 1,
              let n=(a[.size] as? NSNumber)?.intValue else {throw CocoaError(.fileReadCorruptFile)}
        return n
    }
    func clear() throws {
        guard try ensure(false) else {return}
        // 遇到非普通文件时不执行部分删除。
        let owned=try (0..<Self.count).filter {try size($0) != nil}
        for i in owned {try fm.removeItem(at:file(i))}
    }
    func append(_ line:String) throws {
        let bytes=Data((line+"\n").utf8)
        guard bytes.count<=120,Self.valid(line) else {throw CocoaError(.fileWriteUnknown)}
        _=try ensure(true)
        var length=try size(0)
        if let n=length,n>Self.limit {throw CocoaError(.fileReadCorruptFile)}
        if let n=length,n>Self.limit-bytes.count {
            let sizes=try (0..<Self.count).map {try size($0)}
            if sizes[Self.count-1] != nil {try fm.removeItem(at:file(Self.count-1))}
            for i in stride(from:Self.count-2,through:0,by:-1) where sizes[i] != nil {
                try fm.moveItem(at:file(i),to:file(i+1))
            }
            length=nil
        }
        if length==nil {try bytes.write(to:file(0),options:.withoutOverwriting)}
        else {
            let h=try FileHandle(forWritingTo:file(0));defer {try? h.close()}
            try h.seekToEnd();try h.write(contentsOf:bytes)
        }
    }
    // 旧文件、手改文件也不能让 URL、路径或凭据出现在导出里，只接受完整的固定三字段。
    private static func valid(_ line:String)->Bool {
        guard line.utf8.count<=119 else {return false}
        let p=line.split(separator:" ",omittingEmptySubsequences:false)
        guard p.count==3,p[0].count==20,p[0].hasSuffix("Z"),p[1].hasPrefix("stage="),p[2].hasPrefix("outcome="),
              AppleReadStage(rawValue:String(p[1].dropFirst(6))) != nil,
              AppleReadOutcome(rawValue:String(p[2].dropFirst(8))) != nil else {return false}
        let timestamp=Array(p[0].utf8)
        guard timestamp.count==20 else{return false}
        for i in 0..<20 {
            switch i {
            case 4,7: if timestamp[i] != 45 {return false}
            case 10: if timestamp[i] != 84 {return false}
            case 13,16: if timestamp[i] != 58 {return false}
            case 19: if timestamp[i] != 90 {return false}
            default: if !(48...57).contains(timestamp[i]) {return false}
            }
        }
        return true
    }
    func recent() throws -> [String] {
        guard try ensure(false) else{return []}
        var newest:[String]=[]
        for i in 0..<Self.count {
            guard let n=try size(i),n>0 else {continue}
            guard n<=Self.limit else {throw CocoaError(.fileReadCorruptFile)}
            let h=try FileHandle(forReadingFrom:file(i))
            let data:Data
            do {data=try h.read(upToCount:Self.limit+1) ?? Data();try h.close()}
            catch {try? h.close();throw error}
            guard data.count<=Self.limit else{throw CocoaError(.fileReadCorruptFile)}
            var end=data.endIndex
            while end>0 {
                let index=data[..<end].lastIndex(of:10),start=index.map{$0+1} ?? 0
                if end>start,end-start<=119,let line=String(data:data[start..<end],encoding:.utf8),Self.valid(line) {newest.append(line)}
                if newest.count==2000{return Array(newest.reversed())}
                end=index ?? 0
            }
        }
        return Array(newest.reversed())
    }
}
