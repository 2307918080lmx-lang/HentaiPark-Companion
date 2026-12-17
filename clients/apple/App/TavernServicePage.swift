import ParkCore
import SwiftUI

@MainActor struct TavernServicePage:View {
    let session:ProgressSession
    let library:SourceLibrary?
    let tr:(String)->String
    @Environment(\.dismiss) private var dismiss
    @State private var form=TavernServiceSettings()
    @State private var key=""
    @State private var temperature=""
    @State private var maxTokens=""
    @State private var contextTokens=""
    @State private var clear=false
    @State private var ready=false
    @State private var saving=false
    @State private var notice:String?
    @State private var choices:[String]=[]
    @State private var job:Task<Void,Never>?
    private func load() async {
        do {
            form=try await session.tavernServiceSettings()
            temperature=String(form.temperature);maxTokens=String(form.maxTokens);contextTokens=String(form.contextTokens)
            key="";clear=false;ready=true;notice=nil
        } catch { if !Task.isCancelled {notice="加载失败"} }
    }
    private func save() async {
        guard let t=Double(temperature),let out=Int(maxTokens),let ctx=Int(contextTokens) else {notice="模型配置无效";return}
        saving=true;defer {saving=false}
        var value=form;value.temperature=t;value.maxTokens=out;value.contextTokens=ctx
        do { form=try await session.saveTavernService(value,key:key,clear:clear);key="";clear=false;notice="已保存" }
        catch { if !Task.isCancelled {notice="保存失败，请重试"} }
    }
    private func models() {
        guard let library,job==nil else{return}
        choices=[];notice=nil
        job=Task { defer { job=nil }
            do {
                let found=try await session.tavernServiceModels(library,endpoint:form.endpoint,key:key,clear:clear)
                try Task.checkCancellation();choices=found;if found.isEmpty {notice="未找到可用模型"}
            } catch {if !Task.isCancelled {notice="获取模型失败，请检查接口地址和密钥"}}
        }
    }
    var body:some View {
        VStack(alignment:.leading) {
            HStack { Text(tr("AI 服务设置")).font(.headline);Spacer();Button(tr("返回")) {job?.cancel();dismiss()} }
            if ready {
                Form {
                    Text(tr("酒馆需要自行配置兼容 OpenAI 的 AI 服务；对话内容会发送到所选服务。"))
                    TextField(tr("接口地址"),text:$form.endpoint)
                    TextField(tr("模型名称"),text:$form.model)
                    SecureField("API Key",text:$key)
                    Text(tr("留空保留已保存的密钥；更换服务地址时需重新填写。")).font(.caption)
                    if form.hasKey {Toggle(tr("清除已保存的密钥"),isOn:$clear)}
                    TextField(tr("系统 Prompt"),text:$form.prompt)
                    TextField(tr("温度"),text:$temperature)
                    TextField(tr("最大输出 Token 数"),text:$maxTokens)
                    TextField(tr("上下文 Token 数"),text:$contextTokens)
                    Button(tr("获取模型")) {models()}.disabled(form.endpoint.isEmpty || library == nil)
                    if !choices.isEmpty { Menu(tr("选择模型")) {
                        ForEach(choices,id:\.self) {name in Button(name) {form.model=name;choices=[]} }
                    } }
                    Button(tr("保存")) {Task {await save()}}
                }.disabled(saving || job != nil)
            } else { Button(tr("重试")) {Task {await load()}} }
            if job != nil {HStack {ProgressView();Button(tr("取消")) {job?.cancel()}}}
            if let notice {Text(tr(notice)).font(.caption)}
        }.padding().task {await load()}.onDisappear {job?.cancel();key=""}
        .onChange(of:form.endpoint) {_ in choices=[];notice=nil}
        .onChange(of:key) {_ in choices=[]}
        .onChange(of:clear) {_ in choices=[]}
        #if os(macOS)
        .frame(minWidth:480,minHeight:520)
        #endif
    }
}

@MainActor struct TavernFieldPanel:View {
    let session:ProgressSession
    let original:String
    let tr:(String)->String
    let accept:(String)->Bool
    @Environment(\.dismiss) private var dismiss
    @State private var endpoint=""
    @State private var direction=""
    @State private var preview:String?
    @State private var failure:String?
    @State private var task:Task<Void,Never>?
    private func generate(){
        guard task==nil,let library=InstalledSources.library else{return}
        preview=nil;failure=nil
        task=Task {defer{task=nil}
            do {
                let text=try await session.generateTavernField(library,endpoint:endpoint,original:original,direction:direction)
                try Task.checkCancellation();preview=text
            }catch{if !Task.isCancelled{failure="生成失败，请检查模型连接后重试"}}
        }
    }
    var body:some View {
        VStack(alignment:.leading){
            HStack{Text(tr("AI 创作")).font(.headline);Spacer();Button(tr("返回")){task?.cancel();dismiss()}}
            if !endpoint.isEmpty {
                Text(tr("接口地址")+": "+endpoint).lineLimit(2)
                Text(tr("酒馆需要自行配置兼容 OpenAI 的 AI 服务；对话内容会发送到所选服务。")).font(.caption)
                ScrollView{Text(original).frame(maxWidth:.infinity,alignment:.leading)}.frame(maxHeight:90)
                TextField(tr("描述你想创作的内容"),text:$direction).disabled(task != nil)
                if task != nil{HStack{ProgressView();Button(tr("停止生成")){task?.cancel()}}}
                else {Button(tr("生成草稿")){generate()}.disabled(direction.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty)}
                if let text=preview{
                    ScrollView{Text(text).textSelection(.enabled).frame(maxWidth:.infinity,alignment:.leading)}
                    Button(tr("应用")){
                        if accept(text){dismiss()}else{failure="保存失败，请重试"}
                    }
                }
            }
            if let failure {Text(tr(failure)).foregroundColor(.red)}
        }.padding().task {
            do {endpoint=try await session.tavernServiceSettings().endpoint
                if endpoint.isEmpty {failure="请先在酒馆设置中配置 AI 服务"}
            }catch{if !Task.isCancelled{failure="加载失败"}}
        }.onChange(of:direction){_ in preview=nil}.onDisappear{task?.cancel()}
        #if os(macOS)
        .frame(minWidth:440,minHeight:340)
        #endif
    }
}

@MainActor struct TavernProposalPanel:View {
    let session:ProgressSession
    let kind,original:String
    let tr:(String)->String
    let accept:(TavernProposalDraft,Set<String>)->Bool
    @Environment(\.dismiss) private var dismiss
    @State private var endpoint=""
    @State private var free=""
    @State private var structured=false
    @State private var fields:[String:String]=[:]
    @State private var outline:String?
    @State private var proposal:TavernProposalDraft?
    @State private var rows:[TavernProposalDraft.Row]=[]
    @State private var omitted=Set<String>()
    @State private var job:Task<Void,Never>?
    @State private var error:String?
    private var names:[String] {kind=="character" ? ["名称","作者","标签","描述","性格","场景","系统提示词","后置指令","开场白","示例对话","其他开场白"] : ["名称","描述","世界书词条"]}
    private var brief:String {
        structured ? names.compactMap {n in let v=(fields[n] ?? "").trimmingCharacters(in:.whitespacesAndNewlines);return v.isEmpty ? nil : tr(n)+"："+v }.joined(separator:"\n\n") : free
    }
    private func reset(){proposal=nil;rows=[];omitted=[]}
    var body:some View {
        VStack(alignment:.leading){
            HStack{Text(tr("AI 创作酒馆资源")).font(.headline);Spacer();Button(tr("返回")){job?.cancel();dismiss()}}
            Form{
                Text(tr("酒馆需要自行配置兼容 OpenAI 的 AI 服务；对话内容会发送到所选服务。"))
                Text(tr("接口地址")+": "+endpoint)
                DisclosureGroup(tr("内容")){Text(original).font(.caption).textSelection(.enabled)}
                Picker(tr("内容"),selection:$structured){Text(tr("自然语言")).tag(false);Text(tr("结构化输入")).tag(true)}.pickerStyle(.segmented)
                if structured{
                    ForEach(names,id:\.self){n in TextField(tr(n),text:Binding(get:{fields[n] ?? ""},set:{fields[n]=$0}))}
                }else{TextField(tr("描述你想创作的内容"),text:$free)}
                if kind=="lorebook"{
                    Button(tr("生成世界书大纲")){
                        guard let library=InstalledSources.library else{return}
                        outline=nil;reset();error=nil
                        let input=brief
                        job=Task{defer{job=nil}
                            do{let text=try await session.generateTavernOutline(library,endpoint:endpoint,brief:input)
                                try Task.checkCancellation();outline=text
                            }catch{if !Task.isCancelled{self.error="生成失败，请检查模型连接后重试"}}
                        }
                    }.disabled(brief.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty || endpoint.isEmpty)
                    if outline != nil{
                        TextEditor(text:Binding(get:{outline ?? ""},set:{outline=$0})).frame(minHeight:90)
                        HStack{Button(tr("应用")){
                            guard let selected=outline else{return};free=selected;structured=false;outline=nil
                        }.disabled((outline ?? "").trimmingCharacters(in:.whitespacesAndNewlines).isEmpty)
                            Button(tr("取消")){outline=nil}}
                    }
                }
                Button(tr("生成草稿")){
                    guard let library=InstalledSources.library else{return}
                    reset();error=nil
                    job=Task{defer{job=nil}
                        do{
                            let result=try await session.proposeTavernResource(library,endpoint:endpoint,kind:kind,original:original,brief:brief)
                            try Task.checkCancellation();rows=try result.changes();proposal=result
                        }catch{if !Task.isCancelled{self.error="生成失败，请检查模型连接后重试"}}
                    }
                }.disabled(brief.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty || endpoint.isEmpty || outline != nil)
                if let proposal{
                    ForEach(rows){row in
                        Toggle(isOn:Binding(get:{!omitted.contains(row.id)},set:{chosen in if chosen{omitted.remove(row.id)}else{omitted.insert(row.id)}})){
                            VStack(alignment:.leading){Text(row.label);Text(row.value).font(.caption).lineLimit(4)}
                        }
                    }
                    Button(tr("应用")){if accept(proposal,omitted){dismiss()}else{error="保存失败，请重试"}}
                        .disabled(rows.allSatisfy{omitted.contains($0.id)})
                }
            }.disabled(job != nil)
            if job != nil{HStack{ProgressView();Button(tr("取消")){job?.cancel()}}}
            if let error{Text(tr(error)).foregroundColor(.red)}
        }.padding().task{
            do{endpoint=try await session.tavernServiceSettings().endpoint;if endpoint.isEmpty{error="请先在酒馆设置中配置 AI 服务"}}
            catch{if !Task.isCancelled{self.error="加载失败"}}
        }.onChange(of:brief){_ in outline=nil;reset()}.onDisappear{job?.cancel()}
        #if os(macOS)
        .frame(minWidth:480,minHeight:440)
        #endif
    }
}
