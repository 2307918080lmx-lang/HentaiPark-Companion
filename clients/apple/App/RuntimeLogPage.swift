import ParkCore
import SwiftUI
import UniformTypeIdentifiers

private struct RuntimeText: FileDocument {
    static let readableContentTypes: [UTType] = [.plainText]
    let data: Data
    init(_ text: String) { data = Data(text.utf8) }
    init(configuration: ReadConfiguration) throws {
        guard let bytes = configuration.file.regularFileContents else { throw CocoaError(.fileReadCorruptFile) }
        data = bytes
    }
    func fileWrapper(configuration: WriteConfiguration) throws -> FileWrapper { FileWrapper(regularFileWithContents:data) }
}
@MainActor struct AppleRuntimeLogPage: View {
    let session: ProgressSession
    let tr: (String) -> String
    @Environment(\.dismiss) private var dismiss
    @State private var report: AppleRuntimeReport?
    @State private var failed = false
    @State private var busy = false
    @State private var exporting = false
    @State private var document: RuntimeText?
    private func reload(_ scope: AppleDebugScope? = nil) async {
        guard !busy else { return }
        busy=true;defer { busy=false }
        do {
            if let scope { try await session.setDebugScope(scope) }
            report=try await session.runtimeReport();failed=false
        } catch { if !Task.isCancelled { failed=true } }
    }
    var body: some View {
        VStack(alignment:.leading) {
            HStack { Text(tr("运行日志")).font(.headline); Spacer(); Button(tr("关闭")) { dismiss() } }
            if let r=report {
                Text(tr(r.active ? "已开启，仅本次运行有效" : (r.scheduled ? "将在下次启动时开启" : "已关闭")))
                Toggle(tr("脱敏模式"),isOn:Binding(get:{r.redacted},set:{enabled in
                    guard !busy else{return};busy=true
                    Task{defer{busy=false};do{
                        try await session.setRedactedLogs(enabled);report=try await session.runtimeReport();failed=false
                    }catch{if !Task.isCancelled{failed=true}}}
                }))
                Toggle(tr("长效日志"),isOn:Binding(get:{report?.persistent ?? false},set:{ enabled in
                    guard !busy else {return}
                    busy=true
                    Task {
                        defer {busy=false}
                        do {try await session.setLogRetention(enabled);report=try await session.runtimeReport();failed=false}
                        catch {if !Task.isCancelled {failed=true}}
                    }
                }))
                Text(tr("追加保存运行日志，达到 100 MiB 后淘汰最早记录；关闭后立即覆盖历史，仅保留本次运行的最近日志。")).font(.caption)
                HStack {
                    Button(tr("仅本次开启")) { Task { await reload(.currentLaunch) } }
                    Button(tr("仅下次开启")) { Task { await reload(.nextLaunch) } }
                    Button(tr("关闭")) { Task { await reload(.off) } }
                }
                ScrollView { Text(r.presentedText).font(.caption.monospaced()).textSelection(.enabled).frame(maxWidth:.infinity,alignment:.leading) }
                Button(tr("导出诊断日志")) { document=RuntimeText(r.presentedText);exporting=true }
            } else if !failed { ProgressView() }
            if failed { Text(tr("操作失败，请重试")).foregroundColor(.red) }
            Button(tr("刷新")) { Task { await reload() } }
        }.padding().disabled(busy).task { await reload() }
        .fileExporter(isPresented:$exporting, document:document, contentType:.plainText, defaultFilename:"park-diagnostics") { result in
            if case .failure(let error)=result, (error as NSError).code != NSUserCancelledError { failed=true }
            document=nil
        }
        #if os(macOS)
        .frame(minWidth:420,minHeight:320)
        #endif
    }
}
