import SwiftUI
import ParkCore
import ImageIO

/// A sequence belongs to one directory or bundle; identities never cross works or windows.
struct VoiceTimelineGeometry {
  struct Part { let id:String; let start:Int64; let length:Int64 }
  let parts:[Part]
  let duration:Int64
  init?(_ ids:[String], durations:[String:Int64]) {
    guard !ids.isEmpty, Set(ids).count==ids.count else{return nil}
    var rows=[Part](),end:Int64=0
    for id in ids {
      guard let n=durations[id],n>0 else{return nil}
      let next=end.addingReportingOverflow(n);guard !next.overflow else{return nil}
      rows.append(Part(id:id,start:end,length:n));end=next.partialValue
    }
    parts=rows;duration=end
  }
  func target(_ value:Int64)->(id:String,ms:Int64) {
    let v=min(duration,max(0,value))
    let p=parts.first{v < $0.start+$0.length} ?? parts[parts.count-1]
    return(p.id,v-p.start)
  }
  func position(_ id:String,_ ms:Int64)->Int64? {
    guard let p=parts.first(where:{$0.id==id})else{return nil}
    return p.start+min(p.length,max(0,ms))
  }
}
@MainActor final class VoiceSequenceState: ObservableObject {
  @Published var joined=false
  @Published private(set) var durations:[String:Int64]=[:]
  private var pending:(String,Int64)?
  func length(_ id:String,_ seconds:Double) {
    guard seconds.isFinite,seconds>0,seconds<315576000 else{return}
    let n=Int64((seconds*1000).rounded());if n>0 && durations[id] != n{durations[id]=n}
  }
  func request(_ id:String,_ ms:Int64){pending=(id,max(0,ms))}
  func requestedOffset(_ id:String)->Int64?{pending.flatMap{$0.0==id ? $0.1:nil}}
  func acknowledge(_ id:String,ms:Int64){if let p=pending,p.0==id,p.1==ms{pending=nil}}
  func cancel(){pending=nil}
  func clear(){pending=nil;durations=[:];joined=false}
}

@MainActor struct VoiceSequencePanel:View {
  @ObservedObject var state:VoiceSequenceState
  let tracks:[VoiceNode]
  let current:String
  let choices:(VoiceNode)->[VoiceNode]
  let read:(VoiceNode) async throws -> [VoiceCue]
  let now:()->Int64
  let select:(String,Int64)->Void
  let tr:(String)->String
  let close:()->Void
  @State private var selected=""
  @State private var subtitle=""
  @State private var cues:[VoiceCue]=[]
  @State private var failed=false
  @State private var wait=false
  @State private var retry=0
  @State private var loaded:CueRequest?
  @State private var drag:Double?
  private var shown:[VoiceNode]{state.joined ? tracks:tracks.filter{$0.id==current}}
  private var currentSection:VoiceNode?{shown.first{$0.id==selected} ?? shown.first{$0.id==current} ?? shown.first}
  private struct CueRequest:Hashable {let track:String;let node:String;let retry:Int}
  var body:some View {
    let ids=tracks.map(\.id)
    let all=state.joined ? VoiceTimelineGeometry(ids,durations:state.durations):nil
    let span=all ?? VoiceTimelineGeometry([current],durations:state.durations)
    let rows=currentSection.map(choices) ?? []
    let node=rows.first{$0.id==subtitle} ?? rows.first
    let request=CueRequest(track:currentSection?.id ?? "",node:node?.id ?? "",retry:retry)
    VStack(alignment:.leading) {
      HStack {Button(tr("返回"),action:close);Spacer();Text(tr("当前曲目")).font(.headline)}
      Toggle(tr("合并曲目时间轴与字幕"),isOn:$state.joined)
        .onChange(of:state.joined){_ in selected=current;subtitle="";drag=nil}
      if let span {
        TimelineView(.periodic(from:.now,by:0.5)) { _ in
          Slider(value:Binding(get:{drag ?? Double(span.position(current,now()) ?? 0)},set:{drag=$0}),
            in:0...Double(span.duration),onEditingChanged:{editing in
              guard !editing,let value=drag else{return};drag=nil
              let pos=span.target(Int64(value.rounded()));select(pos.id,pos.ms)
            }).accessibilityLabel(Text(tr("当前曲目")))
        }
      }
      if state.joined {
        Picker(tr("当前曲目"),selection:Binding(get:{currentSection?.id ?? ""},set:{selected=$0;subtitle=""})) {
          ForEach(shown){Text(verbatim:$0.name).tag($0.id)}
        }.pickerStyle(.menu)
      }
      if !rows.isEmpty {
        Picker(tr("字幕"),selection:Binding(get:{node?.id ?? ""},set:{subtitle=$0})) {
          ForEach(rows){Text(verbatim:$0.name).tag($0.id)}
        }.pickerStyle(.menu)
      }
      if let section=currentSection,section.id != current {
        Button(section.name){select(section.id,0)}
      }
      if wait {ProgressView()}else if failed{Button(tr("重试")){retry += 1}}
      else if loaded==request && !cues.isEmpty {
        List(cues.indices,id:\.self){i in
          Button { select(request.track,cues[i].startMs) } label:{Text(verbatim:cues[i].text)}
        }.id(request)
      } else {Text(tr("暂无内容")).foregroundColor(.secondary)}
    }.padding().task(id:request){
      cues=[];loaded=nil;failed=false;wait=false
      guard let node else{return}
      wait=true
      do{let found=try await read(node);try Task.checkCancellation();cues=found;loaded=request;wait=false}
      catch{if !Task.isCancelled{failed=true;wait=false}}
    }
  }
}

struct VoiceWorkInformation {
  let title:String
  var authors:[String]=[]
  var tags:[String]=[]
  var description:String?=nil
  var uploaded:String?=nil
}

/// Only selects the work already opened; no station request, sibling lookup or playback transition.
@MainActor struct VoiceInformationPage:View {
  let info:VoiceWorkInformation
  let key:ChapterKey
  let session:ProgressSession?
  let track:String
  let offline:Bool
  let tr:(String)->String
  let close:()->Void
  @State private var stored:SiteWork?
  private var visible:VoiceWorkInformation {
    VoiceWorkInformation(title:info.title, authors:info.authors.isEmpty ? (stored?.authors ?? []):info.authors,
      tags:info.tags.isEmpty ? (stored?.tags ?? []):info.tags, description:info.description ?? stored?.description,
      uploaded:info.uploaded ?? stored?.uploaded)
  }
  var body:some View {
    let info=visible
    VStack(alignment:.leading) {
      HStack {Text(tr("作品详情")).font(.headline);Spacer();Button(tr("返回"),action:close)}
      ScrollView {
        VStack(alignment:.leading,spacing:10) {
          Text(verbatim:info.title).font(.title2)
          Text(verbatim:track)
          if offline {Text(tr("离线播放"))}
          if !info.authors.isEmpty {Text(verbatim:info.authors.joined(separator:" · "))}
          if !info.tags.isEmpty {Text(verbatim:info.tags.joined(separator:" · "))}
          if let uploaded=info.uploaded,!uploaded.isEmpty {Text(verbatim:uploaded)}
          if let body=info.description,!body.isEmpty {Text(verbatim:body)}
        }.frame(maxWidth:.infinity,alignment:.leading).textSelection(.enabled)
      }
    }.padding().task(id:key) {
      stored=nil
      guard let session else{return}
      let match=try? await session.storedVoiceInfo(key)
      guard !Task.isCancelled,match?.id==key.workId else{return}
      stored=match
    }
  }
}

@MainActor struct VoiceDirectoryPage: View {
  let session: ProgressSession
  let library: SourceLibrary
  let site: String
  let work: SiteWork
  let folder: VoiceNode?
  let incognito: Bool
  let tr: (String) -> String
  let back: () -> Void

  @State private var listing: VoiceFolder?
  @State private var child: VoiceNode?
  @State private var playOnOpen = true
  @State private var sequence:[VoiceNode]=[]
  @StateObject private var voiceTimeline=VoiceSequenceState()
  @State private var mediaFilter="all"
  @State private var languageFilter="all"
  @State private var refreshing=false
  @State private var active: ChapterKey?
  @State private var attachment: VoiceNode?
  @State private var attempt = 0
  @State private var loadedAttempt: Int?
  @State private var loading = false
  @State private var selecting = false
  @State private var problem: String?
  @EnvironmentObject private var queue: DownloadQueue
  @State private var savingNodes=Set<String>()
  @State private var savedNodes=Set<String>()
  @State private var failedNodes=Set<String>()
  @StateObject private var prompt = SitePrompt()

  var body: some View {
    if let child {
      VoiceDirectoryPage(session: session, library: library, site: site, work: work, folder: child,
        incognito: incognito, tr: tr, back: { self.child = nil }).id(child.id)
    } else if let active, let listing, let track = listing.entries.first(where: { $0.id == active.chapterId }) {
      MovieReader(key: active, title: track.name, incognito: incognito, showBack: true, tr: tr,
        back: { self.active = nil; sequence=[];voiceTimeline.clear();playOnOpen = true }, library: library, captions: listing.subtitles(for: track),
        tracks: sequence, playOnOpen: playOnOpen, voiceInfo:VoiceWorkInformation(title:work.title,
          authors:work.authors ?? [],tags:work.tags ?? [],description:work.description,uploaded:work.uploaded), voiceTimeline:voiceTimeline, voiceCaptions:{listing.subtitles(for:$0)}, selectTrack: { node, resume in
          playOnOpen = resume
          self.active = ChapterKey(source: active.source, workId: active.workId, chapterId: node.id)
        }).id(active)
    } else {
      VStack(alignment: .leading) {
        Button(tr("返回"), action: back).padding(.horizontal)
        Text(folder?.name ?? work.title).font(.headline).padding(.horizontal)
        List {
          Picker(tr("媒体类型"),selection:$mediaFilter){
            ForEach(["all","audio","video","mixed"],id:\.self){key in Text(tr(["audio":"音频","video":"视频","mixed":"混合"][key] ?? "全部")).tag(key)}
          }.pickerStyle(.menu)
          Picker(tr("语言"),selection:$languageFilter){
            ForEach(["all","chineseSpoken","chineseSubtitled","foreignOriginal"],id:\.self){key in Text(tr(["chineseSpoken":"中文配音","chineseSubtitled":"中文字幕","foreignOriginal":"外语原版"][key] ?? "全部")).tag(key)}
          }.pickerStyle(.menu)
          Button(tr("刷新")){refreshing=true;attempt+=1}.disabled(loading || selecting)
          let visible=listing?.filtered(media:mediaFilter,language:languageFilter,fallback:work.voiceLanguageStatus) ?? []
          ForEach(visible) { node in
            HStack(spacing:8){
            if node.type == "directory" {
              Button(node.name) { child = node }
            } else if node.playable {
              Button(node.name) {
                guard let listing, !selecting else { return }
                selecting = true
                let chosen=visible.filter(\.playable)
                Task {
                  defer { selecting = false }
                  do {
                    sequence=chosen
                    active = try await session.selectVoiceTrack(work: work, site: site, folder: listing,
                      track: node.id, incognito: incognito)
                  } catch { if !Task.isCancelled { problem = "保存失败，请重试" } }
                }
              }.disabled(selecting)
            } else if ["subtitle","image","script"].contains(node.type) {
              Button(node.name) { attachment = node }
            } else { Text(node.name) }
            Spacer()
            if ["audio","video","image","script","subtitle","directory","other","file"].contains(node.type) {
              Button {
                guard !savingNodes.contains(node.id) else{return}
                savingNodes.insert(node.id);failedNodes.remove(node.id)
                Task{
                  defer{savingNodes.remove(node.id)}
                  do{
                    try await session.enqueueVoiceNode(site:site,work:work,node:node,folder:listing)
                    savedNodes.insert(node.id);queue.didEnqueue()
                  }catch{failedNodes.insert(node.id);savedNodes.remove(node.id)}
                }
              }label:{
                if savingNodes.contains(node.id){ProgressView()}else{
                  Image(systemName:failedNodes.contains(node.id) ? "arrow.clockwise" : savedNodes.contains(node.id) ? "checkmark.circle" : "arrow.down.circle")
                    .frame(minWidth:38,minHeight:38)
                }
              }.buttonStyle(.borderless).disabled(savingNodes.contains(node.id))
               .accessibilityLabel(Text(tr(failedNodes.contains(node.id) ? "重试" : savedNodes.contains(node.id) ? "已加入下载队列":"下载")+" "+node.name))
            }
            }.buttonStyle(.borderless)
            if failedNodes.contains(node.id){Text(tr("下载失败")).font(.caption).foregroundColor(.secondary)}
          }
          if loading { ProgressView() }
          if let problem {
            Text(tr(problem))
          }
          if !loading && (listing?.nextPage != nil || loadedAttempt != attempt && problem != nil) {
            Button(tr(problem == nil ? "加载更多" : "重试")) { attempt += 1 }
          }
          if listing != nil && visible.isEmpty && !loading && problem == nil { Text(tr("暂无内容")) }
        }
      }
      .task(id: attempt) {
        guard loadedAttempt != attempt else { return }
        loading = true
        problem = nil
        defer { if !Task.isCancelled { loading = false } }
        do {
          let current = try await prompt.perform { ticket in
            try await session.voiceFolder(library, site: site, work: work, folder: folder,
              after: refreshing ? nil:listing, confirmation: ticket)
          }
          try Task.checkCancellation()
          listing = current
          refreshing=false
          loadedAttempt = attempt
        } catch { if !Task.isCancelled { problem = siteMessage(error) } }
      }
      .siteConfirmation(prompt, tr: tr)
      .sheet(item: $attachment) { node in
        let key=ChapterKey(source:site,workId:work.id,chapterId:node.id)
        if node.type=="subtitle"{
          VoiceCaptionPage(session:session,library:library,key:key,node:node,tr:tr,dismiss:{attachment=nil},seek:nil)
        } else {
          VoiceAttachmentPage(session:session,library:library,key:key,node:node,tr:tr,close:{attachment=nil}).id(node.id)
        }
      }
    }
  }
}

enum VoiceScriptPage {
  static func text(_ data:Data)throws->String {
    guard data.count<=20*1024*1024,let value=String(data:data,encoding:.utf8) else{throw CocoaError(.fileReadCorruptFile)}
    return value
  }
  static func range(_ value:NSString,at offset:Int)->NSRange {
    let start=min(value.length,max(0,offset))
    guard start<value.length else{return NSRange(location:start,length:0)}
    return value.rangeOfComposedCharacterSequences(for:NSRange(location:start,length:min(4096,value.length-start)))
  }
}

@MainActor private struct VoiceAttachmentPage:View {
  let session:ProgressSession
  let library:SourceLibrary
  let key:ChapterKey
  let node:VoiceNode
  let tr:(String)->String
  let close:()->Void
  @State private var image:CGImage?
  @State private var text:String?
  @State private var offsets=[0]
  @State private var retry=0
  @State private var failed=false
  @State private var zoom:CGFloat=1
  @GestureState private var pinching:CGFloat=1
  var body:some View {
    VStack(alignment:.leading,spacing:12){
      HStack{Button(tr("返回"),action:close);Text(node.name).font(.headline).lineLimit(2)}
      if let image{
        GeometryReader{g in
          let size=g.size
          let fit=min(size.width/CGFloat(max(1,image.width)),size.height/CGFloat(max(1,image.height)))
          let scale=min(6,max(1,zoom*pinching))
          ScrollView([.horizontal,.vertical]){
            Image(decorative:image,scale:1).resizable()
              .frame(width:CGFloat(image.width)*fit*scale,height:CGFloat(image.height)*fit*scale)
              .frame(minWidth:size.width,minHeight:size.height)
              .accessibilityLabel(Text(node.name))
              .accessibilityAdjustableAction{direction in
                switch direction{case .increment:zoom=min(6,zoom+1);case .decrement:zoom=max(1,zoom-1);@unknown default:break}
              }
              .simultaneousGesture(MagnificationGesture().updating($pinching){value,state,_ in state=value}
                .onEnded{zoom=max(1,min(6,zoom*$0))})
              .onTapGesture(count:2){zoom=zoom>1 ? 1:2}
          }
        }
      } else if let text{
        let original=text as NSString
        let range=VoiceScriptPage.range(original,at:offsets.last ?? 0)
        ScrollView{Text(verbatim:original.substring(with:range)).textSelection(.enabled).frame(maxWidth:.infinity,alignment:.leading)}.id(range.location)
        HStack{Button(tr("上一页")){_ = offsets.popLast()}.disabled(offsets.count<2);Spacer()
          Button(tr("下一页")){offsets.append(NSMaxRange(range))}.disabled(NSMaxRange(range)>=original.length)}
      } else if failed{
        Text(tr("加载失败"));Button(tr("重试")){retry+=1}
      } else{ProgressView()}
    }.padding().task(id:retry){
      failed=false;image=nil;text=nil;zoom=1;offsets=[0]
      do{
        let bytes=try await session.voiceAttachment(library,key:key,node:node.id)
        try Task.checkCancellation()
        if node.type=="image"{
          let decoded=try await Task.detached{
            guard bytes.count<=20*1024*1024,let source=CGImageSourceCreateWithData(bytes as CFData,[kCGImageSourceShouldCache:false] as CFDictionary),
                  let info=CGImageSourceCopyPropertiesAtIndex(source,0,nil) as? [CFString:Any],
                  let w=info[kCGImagePropertyPixelWidth] as? NSNumber,let h=info[kCGImagePropertyPixelHeight] as? NSNumber,
                  w.doubleValue>0,h.doubleValue>0,w.doubleValue*h.doubleValue<=180_000_000,
                  let result=CGImageSourceCreateThumbnailAtIndex(source,0,[kCGImageSourceCreateThumbnailFromImageAlways:true,kCGImageSourceCreateThumbnailWithTransform:true,kCGImageSourceThumbnailMaxPixelSize:4096] as CFDictionary) else{throw CocoaError(.fileReadCorruptFile)}
            return result
          }.value
          try Task.checkCancellation();image=decoded
        }else{
          let decoded=try await Task.detached{try VoiceScriptPage.text(bytes)}.value
          try Task.checkCancellation();text=decoded
        }
      }catch{if !Task.isCancelled{failed=true}}
    }
  }
}

@MainActor struct VoiceCaptionPage: View {
  let session: ProgressSession
  let library: SourceLibrary?
  let key: ChapterKey
  let node: VoiceNode
  let tr: (String) -> String
  let dismiss: () -> Void
  let seek: ((Int64) -> Void)?
  @State private var attempt = 0
  @State private var cues: [VoiceCue]?
  @State private var failed = false

  var body: some View {
    VStack(alignment: .leading) {
      Button(tr("返回"), action: dismiss).padding(.horizontal)
      Text(node.name).font(.headline).padding(.horizontal)
      if let cues {
        List(cues.indices, id: \.self) { index in
          let cue = cues[index]
          if let seek {
            Button(cue.text) { seek(cue.startMs); dismiss() }
          } else { Text(cue.text) }
        }
      } else if failed { Button(tr("重试")) { attempt += 1 } } else { ProgressView() }
    }.task(id: attempt) {
      do {
        failed = false
        cues = try await session.voiceCues(library, key: key, node: node.id)
      } catch { if !Task.isCancelled { failed = true } }
    }
  }
}

@MainActor struct StoredVoiceReader: View {
  let session: ProgressSession
  let library: SourceLibrary
  let key: ChapterKey
  let title: String
  let workTitle:String
  let incognito: Bool
  let showBack: Bool
  let tr: (String) -> String
  let back: () -> Void
  @State private var folder: VoiceFolder?
  @State private var selected: VoiceNode?
  @StateObject private var voiceTimeline=VoiceSequenceState()
  @State private var playOnOpen = true
  @State private var failed = false
  @State private var attempt = 0

  var body: some View {
    Group {
      if let folder, let selected {
        let current = ChapterKey(source: key.source, workId: key.workId, chapterId: selected.id)
        MovieReader(key: current, title: selected.name, incognito: incognito, showBack: showBack, tr: tr,
          back: back, library: library, captions: folder.subtitles(for: selected),
          tracks: folder.entries.filter(\.playable), playOnOpen: playOnOpen, voiceInfo:VoiceWorkInformation(title:workTitle),
          voiceTimeline:voiceTimeline,voiceCaptions:{folder.subtitles(for:$0)},selectTrack: { track, resume in
            playOnOpen = resume
            self.selected = track
          }).id(current)
      } else if failed {
        Button(tr("返回"), action: back)
        Button(tr("重试")) { attempt += 1 }
      } else { ProgressView() }
    }.task(id: attempt) {
      guard folder == nil else { return }
      failed = false
      do {
        let snapshot = try await session.storedVoiceFolder(key, title: title)
        guard let node = snapshot.entries.first(where: { $0.id == key.chapterId && $0.playable })
        else { throw SiteReadError.malformed }
        try Task.checkCancellation()
        selected = node
        folder = snapshot
      } catch { if !Task.isCancelled { failed = true } }
    }
  }
}
