import ParkCore
import SwiftUI

@MainActor struct SubscriptionPage: View {
  let session: ProgressSession
  let locale: String
  let incognito: Bool
  let tr: (String) -> String
  let back: () -> Void
  var fromSettings = false
  @State private var showingRecords = false
  private var showsTargets: Bool { !fromSettings || !showingRecords }
  private var showsEvents: Bool { !fromSettings || showingRecords }
  @State private var data: SubscriptionUpdates?
  private struct OpenedUpdate {
    let event: SubscriptionUpdates.Event
    let site: InstalledSite
    let work: SiteWork
  }
  @State private var destination: OpenedUpdate?
  @State private var content:SubscriptionUpdates.Target?
  @State private var joined=false
  @StateObject private var prompt = SitePrompt()
  @State private var hours = 6
  #if os(iOS)
    @ObservedObject private var scheduler = SubscriptionScheduler.shared
    @State private var notifications = false
    @State private var preview = false
  #endif
  @State private var editor: SubscriptionDraft?
  @State private var removing: SubscriptionUpdates.Target?
  @State private var deletingEvent: SubscriptionUpdates.Event?
  @State private var clearingEvents = false
  @State private var pageStarts: [SubscriptionUpdates.Event] = []
  @State private var displayedPage: String?
  @State private var retry = 0
  @State private var operation: Task<Void, Never>?
  @State private var status: String?

  var body: some View {
    Group {
      if let target=content,let library=InstalledSources.library{
        SubscriptionContentDestination(session:session,library:library,source:target.source,dimension:target.dimension,value:target.target,label:target.label,locale:locale,incognito:incognito,tr:tr,close:{content=nil})
          .id([target.source,target.dimension,target.target])
      }else if joined,let library=InstalledSources.library{
        AppleJoinedTargets(session:session,library:library,locale:locale,incognito:incognito,tr:tr,close:{joined=false})
      }else if let opened = destination, let library = InstalledSources.library {
        SiteDetails(session: session, library: library, site: opened.site,
                    workId: opened.work.id,
                    preview: nil, locale: locale, incognito: incognito, tr: tr,
                    startChapter: opened.event.route.kind == "chapter" ? opened.event.route.chapterId : nil,
                    openedDetail: opened.work, openedEvent: opened.event.unread ? opened.event.key : nil) {
          destination = nil; retry += 1
        }.id(opened.event.key)
      } else {
        VStack(alignment: .leading) {
          HStack {
            Button(tr("返回")) {
              if fromSettings && showingRecords {
                showingRecords = false
                if !pageStarts.isEmpty { run(page: []) {} }
              } else { back() }
            }
            Text(tr(showsEvents ? "订阅更新" : "订阅")).font(.headline)
            Spacer()
            if showsEvents, let data, !data.events.isEmpty {
              Menu(tr("管理")) {
                Button(tr("全部标为已读")) { run { try await session.readAllSubscriptionEvents() } }
                Button(tr("清空订阅更新"), role: .destructive) { clearingEvents = true }
              }
              .accessibilityLabel(tr("管理") + " · " + tr("订阅更新"))
              .disabled(operation != nil)
            }
          }.padding(.horizontal)
          if showsEvents, let data, !pageStarts.isEmpty || data.events.count > 100 {
            HStack {
              if !pageStarts.isEmpty {
                Button(tr("上一页")) { run(page: Array(pageStarts.dropLast())) {} }
              }
              Spacer()
              if data.events.count > 100 {
                Button(tr("下一页")) { run(page: pageStarts + [data.events[99]]) {} }
              }
            }.disabled(operation != nil).padding(.horizontal)
          }
          List {
            if let status { Text(tr(status)) }
            if let data {
              if fromSettings && !showingRecords {
                Button(tr("订阅更新")) { showingRecords = true }
              }
              if showsTargets {
                Picker(tr("自动检查订阅"), selection: Binding(get: { hours }, set: setHours)) {
                  ForEach(Array(Set([0, 1, 3, 6, 12, 24, hours])).sorted(), id: \.self) { item in
                    Text(item == 0 ? tr("关闭") : tr("每 {hours} 小时").replacingOccurrences(of: "{hours}", with: String(item))).tag(item)
                  }
                }.pickerStyle(.menu).accessibilityIdentifier("subscription-interval").disabled(operation != nil)
                #if os(iOS)
                  if scheduler.schedulingFailed { Text(tr("系统未安排后台刷新，仍可手动检查订阅。")) }
                  Toggle(tr("订阅系统通知"), isOn: Binding(get: { notifications }, set: { value in
                    run {
                      if value {
                        let allowed = try await SubscriptionNotifications.shared.requestPermission()
                        guard allowed else {
                          status = "需要通知权限才能发送更新提醒"
                          return
                        }
                      }
                      try await session.setSubscriptionNotifications(value, preview: false)
                      notifications = value
                      if value { try await SubscriptionNotifications.shared.deliver(session) }
                    }
                  })).disabled(operation != nil)
                  if notifications {
                    Toggle(tr("通知中显示内容标题"), isOn: Binding(get: { preview }, set: { value in
                      run {
                        try await session.setSubscriptionNotifications(value, preview: true)
                        preview = value
                      }
                    })).disabled(operation != nil)
                  }
                #endif
                if operation != nil {
                  Button(tr("取消")) { operation?.cancel() }
                } else {
                  Button(tr("检查订阅更新")) {
                    run {
                      guard let library = InstalledSources.library else { throw SiteReadError.malformed }
                      if try await !session.checkSubscriptions(library, force: true) {
                        status = "部分订阅检查失败，请查看订阅状态"
                      }
                      #if os(iOS)
                        try await SubscriptionNotifications.shared.deliver(session)
                      #endif
                    }
                  }
                }
              }
              if showsEvents {
                if data.events.isEmpty { Text(tr("暂无订阅更新")) }
                ForEach(Array(data.events.prefix(100))) { event in
                  HStack {
                  Button {
                    run {
                      try await open(event)
                    }
                  } label: {
                    VStack(alignment: .leading) {
                      Text(event.title)
                      Text(tr(event.unread ? "未读" : "已读")).font(.caption)
                    }
                  }.buttonStyle(.borderless).disabled(operation != nil)
                  Spacer()
                  Button(role: .destructive) { deletingEvent = event } label: {
                    Image(systemName: "trash")
                  }.accessibilityLabel(tr("删除订阅更新") + " " + event.title)
                   .buttonStyle(.borderless).disabled(operation != nil)
                  }
                }
              }
              if showsTargets {
                Section(header: Text(tr("订阅状态"))) {
                  Button(tr("已加入或已关注")){joined=true}
                  Button(tr("添加订阅")) { editor = SubscriptionDraft(original: nil) }
                  if data.targets.isEmpty { Text(tr("还没有订阅")) }
                  ForEach(data.targets) { target in
                    HStack {
                      VStack(alignment: .leading) {
                        Button(target.label){content=target}.buttonStyle(.borderless)
                        Text(target.error.isEmpty ? tr(target.enabled ? "检查已开启" : "检查已暂停")
                             : tr("检查失败：{code}").replacingOccurrences(of: "{code}", with: target.error)).font(.caption)
                      }
                      Spacer()
                      Menu(tr("管理")) {
                        Button(tr("编辑订阅")) { editor = SubscriptionDraft(original: target) }
                        Button(tr(target.enabled ? "暂停检查" : "恢复检查")) {
                          run { try await session.setSubscriptionOption(target.id, check: !target.enabled) }
                        }
                        Button(tr(target.notify ? "关闭此订阅通知" : "开启此订阅通知")) {
                          run { try await session.setSubscriptionOption(target.id, notify: !target.notify) }
                        }
                        Button(tr("移除订阅"), role: .destructive) { removing = target }
                      }.disabled(operation != nil)
                    }
                  }
                }
              }
            } else if status != nil {
              Button(tr("重试")) { retry += 1 }
            } else { ProgressView() }
          }.id(displayedPage)
        }
      }
    }.task(id: retry) {
      do {
        let settings = try await session.privacySettings()
        hours = settings.subscriptionHours
        #if os(iOS)
          notifications = settings.subscriptionNotifications == true
          preview = settings.subscriptionNotificationPreview == true
        #endif
        data = try await session.subscriptionUpdates(after: pageStarts.last)
      } catch { if !Task.isCancelled { status = "加载失败" } }
    }.sheet(item: $editor) { draft in
      SubscriptionEditor(session: session, original: draft.original, locale: locale, tr: tr) {
        editor = nil
        retry += 1
      }
    }.alert(tr("移除订阅"), isPresented: Binding(get: { removing != nil }, set: { if !$0 { removing = nil } }),
             presenting: removing) { target in
      Button(tr("取消"), role: .cancel) {}
      Button(tr("移除"), role: .destructive) { run { try await session.removeSubscription(target.id) } }
    } message: { target in Text(target.label) }
    .alert(tr("删除订阅更新"), isPresented: Binding(get: { deletingEvent != nil }, set: { if !$0 { deletingEvent=nil } }),
           presenting: deletingEvent) { event in
      Button(tr("取消"), role: .cancel) {}
      Button(tr("删除"), role: .destructive) {
        run {
          try await session.removeSubscriptionEvents(event.key)
          if data?.events.count == 1 { _ = pageStarts.popLast() }
        }
      }
    } message: { Text($0.title) }
    .alert(tr("清空订阅更新"), isPresented: $clearingEvents) {
      Button(tr("取消"), role: .cancel) {}
      Button(tr("清空"), role: .destructive) {
        run { try await session.removeSubscriptionEvents(nil); pageStarts.removeAll() }
      }
    } message: { Text(tr("仅删除更新记录，保留订阅和已检查状态，不会重复推送已发现的内容。")) }
    .siteConfirmation(prompt, tr: tr).onDisappear { operation?.cancel() }
  }

  private func open(_ event: SubscriptionUpdates.Event) async throws {
    guard let library = InstalledSources.library,
          let site = try await session.installedSites(library).first(where: { $0.key == event.source })
    else { throw SiteReadError.malformed }
    let work: SiteWork
    if event.route.kind == "post" {
      let target = try await session.subscriptionPostTarget(event: event.key, source: site.key)
      var visited = Set<String>()
      var cursor: String?
      while true {
        let page = try await prompt.perform {
          try await session.subscriptionPostPage(library, source: site.key, target: target, id: event.route.id,
                                                  cursor: cursor, confirmation: $0)
        }
        if let found = page.work { work = found; break }
        guard let next = page.next, visited.insert(next).inserted else { throw SiteReadError.malformed }
        cursor = next
      }
    } else {
      let id = event.route.kind == "chapter" ? event.route.workId : event.route.id
      guard site.detail, !id.isEmpty else { throw SiteReadError.malformed }
      work = try await prompt.perform { try await session.siteDetail(library, site: site.key, id: id, confirmation: $0) }
    }
    try Task.checkCancellation()
    destination = OpenedUpdate(event: event, site: site, work: work)
  }

  private func setHours(_ value: Int) {
    run {
      try await session.setSubscriptionHours(value)
      hours = value
      await SubscriptionScheduler.shared.schedule(hours: value)
    }
  }

  private func run(page: [SubscriptionUpdates.Event]? = nil, _ action: @escaping @MainActor () async throws -> Void) {
    guard operation == nil else { return }
    status = nil
    operation = Task {
      defer { operation = nil }
      do {
        try await action()
        let next = page ?? pageStarts
        let updates = try await session.subscriptionUpdates(after: next.last)
        try Task.checkCancellation()
        data = updates
        pageStarts = next
        displayedPage = next.last?.key
      } catch { if !Task.isCancelled { status = "加载失败" } }
    }
  }
}

@MainActor private struct AppleJoinedTargets:View{
  let session:ProgressSession
  let library:SourceLibrary
  let locale:String
  let incognito:Bool
  let tr:(String)->String
  let close:()->Void
  @State private var sources:[SubscriptionJoinedSource]?
  @State private var selected:SubscriptionJoinedSource?
  @State private var communities=false
  @State private var target:SubscriptionJoinedRow?
  @State private var rows:[SubscriptionJoinedRow]=[]
  @State private var input=""
  @State private var query=""
  @State private var cursor:String?
  @State private var next:String?
  @State private var visited=Set<String>()
  @State private var loading=true
  @State private var error:String?
  @State private var revision=0
  @StateObject private var prompt=SitePrompt()
  var body:some View{
    Group{
      if let target,let selected{
        SubscriptionContentDestination(session:session,library:library,source:selected.id,dimension:"posts",value:target.id,label:target.label ?? target.id,locale:locale,incognito:incognito,tr:tr,close:{self.target=nil})
      }else{
        List{
          Button(tr("返回")){if selected==nil{close()}else{selected=nil;reset()}}
          if let selected{
            Text(selected.name).font(.headline)
            if selected.communities{Toggle(tr("已加入频道"),isOn:Binding(get:{communities},set:{communities=$0;reset()}))}
            TextField(tr("搜索"),text:$input).onSubmit{search()}
            Button(tr("搜索")){search()}
            ForEach(rows){r in Button(r.label ?? r.id){target=r}}
            if let next,!loading,error==nil{Button(tr("加载更多")){cursor=next;revision+=1}}
            if !loading,error==nil,rows.isEmpty{Text(tr("暂无内容"))}
          }else if let sources{
            ForEach(sources){s in Button(s.name){selected=s;communities=false;input="";query="";reset()}}
            if sources.isEmpty{Text(tr("暂无内容"))}
          }
          if let error{Text(tr(error));Button(tr("重试")){revision+=1}}
          if loading{ProgressView()}
        }
      }
    }.task(id:revision){
      loading=true;error=nil
      defer{if !Task.isCancelled{loading=false}}
      do{
        if let selected{
          let token=cursor
          let result=try await prompt.perform{try await session.joinedTargets(library,site:selected,communities:communities,query:query,cursor:token,confirmation:$0)}
          try Task.checkCancellation()
          var tested=token==nil ? Set<String>():visited
          if let n=result.next,!tested.insert(n).inserted{throw SiteReadError.malformed}
          rows=SourceResultsMerge.page(rows,result.rows,replace:token==nil,id:\.id);visited=tested;next=result.next
        }else{let list=try await session.joinedSources(library);try Task.checkCancellation();sources=list}
      }catch{if !Task.isCancelled{self.error=siteMessage(error)}}
    }.siteConfirmation(prompt,tr:tr)
  }
  private func reset(){cursor=nil;next=nil;visited=[];rows=[];revision+=1}
  private func search(){query=input.trimmingCharacters(in:.whitespacesAndNewlines);reset()}
}

@MainActor private struct SubscriptionContentDestination:View{
  let session:ProgressSession
  let library:SourceLibrary
  let source,dimension,value,label,locale:String
  let incognito:Bool
  let tr:(String)->String
  let close:()->Void
  @State private var site:InstalledSite?
  @State private var query:DetailSearchTag?
  @State private var error:String?
  @State private var retry=0
  @StateObject private var prompt=SitePrompt()
  var body:some View{
    Group{
      if let site,dimension=="work"{
        SiteDetails(session:session,library:library,site:site,workId:value,preview:nil,locale:locale,incognito:incognito,tr:tr,close:close)
      }else if let site,dimension=="posts"{
        AppleSubscriptionPosts(session:session,library:library,site:site,value:value,label:label,locale:locale,incognito:incognito,tr:tr,close:close)
      }else if let site,let query {
        SourceResults(session:session,library:library,site:site,locale:locale,incognito:incognito,tr:tr,startingTag:query,close:close)
      }else {VStack{Button(tr("返回"),action:close);if let error{Text(tr(error));Button(tr("重试")){retry+=1}}else{ProgressView()}}}
    }.task(id:retry){
      error=nil
      do {
        guard let found=try await session.installedSites(library).first(where:{$0.key==source})else{throw SiteReadError.malformed}
        let resolved:DetailSearchTag?
        if dimension=="work" || dimension=="posts"{resolved=nil}
        else{resolved=try await prompt.perform{try await session.subscriptionSearch(library,site:found,dimension:dimension,target:value,confirmation:$0)}}
        try Task.checkCancellation();query=resolved;site=found
      }catch{if !Task.isCancelled{self.error=siteMessage(error)}}
    }.siteConfirmation(prompt,tr:tr)
  }
}

@MainActor private struct AppleSubscriptionPosts:View{
  let session:ProgressSession
  let library:SourceLibrary
  let site:InstalledSite
  let value,label,locale:String
  let incognito:Bool
  let tr:(String)->String
  let close:()->Void
  @StateObject private var prompt=SitePrompt()
  @State private var rows:[SubscriptionPostSummary]=[]
  @State private var cursor:String?
  @State private var visited=Set<String>()
  @State private var more=false
  @State private var replacement=true
  @State private var loading=true
  @State private var error:String?
  @State private var retry=0
  @State private var filter="all"
  @State private var reveal=false
  @State private var hidePreview=false
  @State private var confirm=false
  @State private var album:Data?
  @State private var shorts=false
  @State private var offersShorts=false
  @State private var clipIndex=0
  @State private var post:SiteWork?
  @State private var opening:String?
  @State private var failedOpen:String?
  private let modes=[("all","全部"),("image","图片"),("video","视频"),("text","纯文本"),("media","仅有媒体")]
  private var visible:[SubscriptionPostSummary]{rows.filter{$0.matches(filter) && (!hidePreview || !$0.onlyPreview)}}
  private struct Clip{let owner,title,id:String}
  private var clips:[Clip]{rows.filter{!hidePreview || !$0.onlyPreview}.flatMap{r in r.videoIDs.map{Clip(owner:r.id,title:r.title,id:$0)}}}
  var body:some View{
    Group{
      if let post{
        SiteDetails(session:session,library:library,site:site,workId:post.id,preview:nil,locale:locale,incognito:incognito,tr:tr,openedDetail:post,close:{self.post=nil})
      }else if shorts{
        VStack{
          HStack{
            Button(tr("返回")){shorts=false}
            Spacer()
            Button(tr("上一页")){clipIndex-=1}.disabled(clipIndex==0)
            Button(tr("下一页")){clipIndex+=1}.disabled(clipIndex+1>=clips.count)
          }.padding(.horizontal)
          if clips.indices.contains(clipIndex){
            let clip=clips[clipIndex]
            MovieReader(key:ChapterKey(source:site.key,workId:clip.owner,chapterId:clip.id),title:clip.title,incognito:true,showBack:false,tr:tr,back:{shorts=false},library:library).id([site.key,clip.owner,clip.id])
          }else if !loading{Text(tr("暂无内容"))}
          if let error{Text(tr(error));Button(tr("重试")){retry+=1}}
          else if loading{ProgressView()}
          else if more{Button(tr("加载更多")){replacement=false;retry+=1}}
        }
      }else if let album{
        SiteAlbumPage(session:session,library:library,site:site,scope:album,locale:locale,incognito:incognito,tr:tr){self.album=nil}
      }else{
        List{
          Button(tr("返回"),action:close);Text(label).font(.headline)
          HStack{
            Button(tr("刷新")){replacement=true;retry+=1}.disabled(loading)
            if site.album{Button(tr("相册")){album=try? JSONEncoder().encode(["target":value])}}
            if offersShorts{Button(tr("短视频模式")){clipIndex=0;shorts=true}}
          }.buttonStyle(.borderless)
          Picker(tr("筛选"),selection:$filter){ForEach(modes.indices,id:\.self){i in Text(tr(modes[i].1)).tag(modes[i].0)}}
          Button(tr(reveal ? "隐藏被过滤内容":"显示被过滤内容")){if reveal{toggle(false)}else{confirm=true}}
          Button(tr(hidePreview ? "显示预览内容":"隐藏预览内容")){hidePreview.toggle()}
          ForEach(visible){item in Button(item.title){error=nil;failedOpen=nil;opening=item.id}}
          if let error{Text(tr(error));Button(tr("重试")){
            if let failedOpen {opening=failedOpen;self.failedOpen=nil;self.error=nil}else{retry+=1}
          }}
          else if loading{ProgressView()}
          else if more{Button(tr("加载更多")){replacement=false;retry+=1}}
          else if visible.isEmpty{Text(tr("暂无内容"))}
        }
      }
    }.task(id:site.key){
      do{let offered=try await session.hasSubscriptionShorts(library,source:site.key);try Task.checkCancellation();offersShorts=offered}catch{}
    }.task(id:retry){
      let replace=replacement;let token=replace ? nil:cursor
      loading=true;error=nil
      defer{if !Task.isCancelled{loading=false}}
      do{
        let batch=try await prompt.perform{try await session.subscriptionPosts(library,site:site,target:value,cursor:token,reveal:reveal,confirmation:$0)}
        try Task.checkCancellation()
        var progress=replace ? Set<String>():visited
        if let next=batch.next,!progress.insert(next).inserted{throw SiteReadError.malformed}
        rows=SourceResultsMerge.page(rows,batch.rows,replace:replace,id:\.id);visited=progress;cursor=batch.next;more=batch.next != nil
      }catch{if !Task.isCancelled{self.error=siteMessage(error)}}
    }.task(id:opening){
      guard let id=opening,let row=rows.first(where:{$0.id==id}) else{return}
      do{let w=try await session.openSubscriptionPost(row,site:site.key);try Task.checkCancellation();post=w;opening=nil}
      catch{if !Task.isCancelled{self.error=siteMessage(error);failedOpen=id;opening=nil}}
    }.siteConfirmation(prompt,tr:tr).alert(tr("内容已屏蔽"),isPresented:$confirm){
      Button(tr("取消"),role:.cancel){};Button(tr("继续")){toggle(true)}
    }
  }
  private func toggle(_ value:Bool){opening=nil;failedOpen=nil;post=nil;rows=[];visited=[];cursor=nil;more=false;reveal=value;replacement=true;retry+=1}
}

private struct SubscriptionDraft: Identifiable {
  let original: SubscriptionUpdates.Target?
  var id: String { original?.id ?? "" }
}

@MainActor private struct SubscriptionEditor: View {
  let session: ProgressSession
  let original: SubscriptionUpdates.Target?
  let locale: String
  let tr: (String) -> String
  let saved: () -> Void
  @Environment(\.dismiss) private var dismiss
  @State private var sites: [SubscriptionSite]?
  @State private var source: String
  @State private var dimension: String
  @State private var input: String
  @State private var label: String
  @State private var busy = false
  @State private var error: String?
  @State private var attempt = 0

  init(session: ProgressSession, original: SubscriptionUpdates.Target?, locale: String, tr: @escaping (String) -> String,
       saved: @escaping () -> Void) {
    self.session = session
    self.original = original
    self.locale = locale
    self.tr = tr
    self.saved = saved
    _source = State(initialValue: original?.source ?? "")
    _dimension = State(initialValue: original?.dimension ?? "")
    _input = State(initialValue: original?.target ?? "")
    _label = State(initialValue: original?.label ?? "")
  }

  var body: some View {
    VStack(alignment: .leading, spacing: 12) {
      Text(tr(original == nil ? "添加订阅" : "编辑订阅")).font(.headline)
      Form {
        if original == nil {
          if let sites {
            if sites.isEmpty { Text(tr("不支持此订阅维度")) }
            else {
              Picker(tr("订阅站点"), selection: Binding(get: { source }, set: { value in
                source = value
                dimension = sites.first { $0.key == value }?.dimensions.first?.key ?? ""
              })) {
                ForEach(sites, id: \.key) { site in Text(site.name).tag(site.key) }
              }
              if let site = sites.first(where: { $0.key == source }) {
                Picker(tr("订阅维度"), selection: $dimension) {
                  ForEach(site.dimensions, id: \.key) { item in Text(item.label).tag(item.key) }
                }
              }
            }
          } else if error != nil { Button(tr("重试")) { attempt += 1 } }
          else { ProgressView() }
        }
        TextField(tr("订阅目标"), text: $input)
        TextField(tr("备注名称（可选）"), text: $label)
        if let error { Text(tr(error)) }
      }
      HStack {
        Button(tr("取消")) { dismiss() }
        Spacer()
        Button(tr("保存"), action: save)
          .disabled(source.isEmpty || dimension.isEmpty || input.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
      }
    }
    .padding().disabled(busy).interactiveDismissDisabled(busy)
    .task(id: attempt) {
      guard original == nil else { return }
      error = nil
      do {
        guard let library = InstalledSources.library else { throw SiteReadError.malformed }
        let found = try await session.subscriptionSites(library, locale: locale)
        try Task.checkCancellation()
        sites = found
        source = found.first?.key ?? ""
        dimension = found.first?.dimensions.first?.key ?? ""
      } catch { if !Task.isCancelled { self.error = "站点加载失败，请重试" } }
    }
  }

  private func save() {
    guard !busy else { return }
    error = nil
    busy = true
    Task {
      defer { busy = false }
      do {
        guard let library = InstalledSources.library else { throw SiteReadError.malformed }
        if try await session.saveSubscription(library, original: original?.id, source: source, dimension: dimension,
                                              input: input, label: label) { saved() }
        else { error = "该订阅目标已存在" }
      } catch { self.error = "订阅保存失败，请重试" }
    }
  }
}
