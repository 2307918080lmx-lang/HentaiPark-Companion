import SwiftUI
import ParkCore

private struct AppleRuleDraft: Identifiable {
    let id=UUID()
    let scope:AppleRuleScope
    let original:String?
    let aliases:[String]
}

private struct AppleRuleConfirmation:Identifiable {
    let id=UUID()
    let title, detail:String
    let change:AppleRuleChange
}

@MainActor struct AppleContentRulePage:View {
    let session:ProgressSession
    let tr:(String)->String
    let back:()->Void
    @State private var rules:AppleRuleList?
    @State private var editor:AppleRuleDraft?
    @State private var confirm:AppleRuleConfirmation?
    @State private var failed:String?
    @State private var busy=false
    @State private var tick=0

    var body:some View {
        VStack(alignment:.leading,spacing:8) {
            HStack {
                Button(tr("返回"),action:back)
                Text(tr("内容过滤")).font(.headline)
                Spacer()
                Button(tr("刷新")) {tick += 1}
            }.padding(.horizontal).disabled(busy)
            if let failed { Text(tr(failed)).padding(.horizontal) }
            if let rules { list(rules) }
            else if failed == nil { ProgressView() }
        }
        .task(id:tick){await reload()}
        .sheet(item:$editor){draft in
            AppleRuleEditor(draft:draft,tr:tr) {term,names in
                try await save(.edit(draft.scope,original:draft.original,term:term,aliases:names))
                editor=nil
            } cancel:{editor=nil}
        }
        .alert(item:$confirm){ask in
            Alert(title:Text(tr(ask.title)),message:Text(ask.detail),primaryButton:.destructive(Text(tr("确定"))){commit(ask.change)},secondaryButton:.cancel(Text(tr("取消"))))
        }
    }
    private func list(_ rules:AppleRuleList)->some View {
        List {
            Section(header:Text(tr("屏蔽词"))) { rows(rules.custom,scope:.custom) }
            Section(header:Text(tr("预设屏蔽"))) {
                ForEach(rules.groups){g in
                    DisclosureGroup(tr(g.name)) {
                        flag(g,.on,"启用",g.on)
                        flag(g,.title,"同时匹配标题",g.title)
                        flag(g,.strong,"扩大匹配范围",g.strong)
                        DisclosureGroup(tr("普通规则")) {rows(g.ordinary,scope:.preset(g.id,expanded:false))}
                        DisclosureGroup(tr("扩大范围规则")) {rows(g.expanded,scope:.preset(g.id,expanded:true))}
                        Button(tr("恢复默认标签")) {
                            confirm=AppleRuleConfirmation(title:"恢复默认标签",detail:tr(g.name)+" · "+tr("将替换此组手动修改的标签，是否继续？"),change:.reset(g.id))
                        }
                    }
                }
            }
            blocked(rules.works,author:false)
            blocked(rules.authors,author:true)
        }.disabled(busy)
    }
    @ViewBuilder private func rows(_ entries:[AppleRuleEntry],scope:AppleRuleScope)->some View {
        Button(tr("添加")){editor=AppleRuleDraft(scope:scope,original:nil,aliases:[])}
        ForEach(entries){entry in
            HStack {
                Button {
                    editor=AppleRuleDraft(scope:scope,original:entry.id,aliases:entry.aliases)
                } label: {
                    VStack(alignment:.leading){
                        Text(verbatim:entry.id)
                        Text(tr("{count} 个多语言别名").replacingOccurrences(of:"{count}",with:String(entry.aliases.count))).font(.caption)
                    }
                }.buttonStyle(.borderless)
                Spacer()
                Button(tr("取消屏蔽")){
                    confirm=AppleRuleConfirmation(title:"取消屏蔽",detail:entry.id,change:.remove(scope,term:entry.id))
                }.buttonStyle(.borderless)
            }
        }
    }
    private func flag(_ g:AppleRuleGroup,_ name:AppleRuleFlag,_ label:String,_ value:Bool)->some View {
        Toggle(tr(label),isOn:Binding(get:{value},set:{commit(.flag(g.id,name,$0))}))
    }
    @ViewBuilder private func blocked(_ entries:[AppleBlockedItem],author:Bool)->some View {
        if !entries.isEmpty {
            Section(header:Text(tr(author ? "已屏蔽作者":"已屏蔽作品"))) {
                ForEach(entries){entry in
                    HStack {
                        VStack(alignment:.leading){Text(verbatim:entry.label);Text(verbatim:entry.id).font(.caption)}
                        Spacer()
                        Button(tr("取消屏蔽")){
                            confirm=AppleRuleConfirmation(title:"取消屏蔽",detail:entry.label+" · "+entry.id,change:.unblock(id:entry.id,author:author))
                        }.buttonStyle(.borderless)
                    }
                }
            }
        }
    }
    private func reload() async {
        guard !busy else{return}
        do {let fresh=try await session.contentRules();try Task.checkCancellation();rules=fresh;failed=nil}
        catch {if !Task.isCancelled{failed="加载失败"}}
    }
    private func save(_ change:AppleRuleChange) async throws {
        guard !busy,let previous=rules else{throw CancellationError()}
        busy=true;defer{busy=false}
        rules=try await session.changeContentRule(change,from:previous);failed=nil
    }
    private func commit(_ change:AppleRuleChange) {
        Task {do {try await save(change)} catch is CancellationError {}
            catch {failed=(error as? AppleRuleProblem)?.key ?? "保存失败，请重试"}}
    }
}

@MainActor private struct AppleRuleEditor:View {
    let draft:AppleRuleDraft
    let tr:(String)->String
    let save:(String,[String]) async throws->Void
    let cancel:()->Void
    @State private var term:String
    @State private var translations:String
    @State private var failed:String?
    @State private var busy=false
    init(draft:AppleRuleDraft,tr:@escaping(String)->String,save:@escaping(String,[String]) async throws->Void,cancel:@escaping()->Void){
        self.draft=draft;self.tr=tr;self.save=save;self.cancel=cancel
        _term=State(initialValue:draft.original ?? "");_translations=State(initialValue:draft.aliases.joined(separator:"\n"))
    }
    var body:some View {
        VStack(alignment:.leading,spacing:12) {
            Text(tr("编辑屏蔽规则")).font(.headline)
            TextField(tr("屏蔽词"),text:$term)
            Text(tr("多语言别名（每行一个）"))
            TextEditor(text:$translations).frame(minHeight:72,maxHeight:160)
            if let failed {Text(tr(failed))}
            HStack{Button(tr("取消"),action:cancel);Spacer();Button(tr("保存")){submit()}}
        }.padding().disabled(busy).interactiveDismissDisabled(busy)
    }
    private func submit(){
        guard !busy else{return};busy=true;failed=nil
        let value=term, names=translations.components(separatedBy:.newlines)
        Task{defer{busy=false};do{try await save(value,names)}
            catch{if !Task.isCancelled{failed=(error as? AppleRuleProblem)?.key ?? "保存失败，请重试"}}}
    }
}
