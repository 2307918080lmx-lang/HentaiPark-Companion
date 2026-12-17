import Foundation
import SwiftUI
#if os(iOS)
import UIKit
private typealias ReadingFont = UIFont
private typealias ReadingColor = UIColor
#elseif os(macOS)
import AppKit
private typealias ReadingFont = NSFont
private typealias ReadingColor = NSColor
#endif

/// Offsets belong to the displayed UTF-16 string. The caller maps them through NovelPresentation before saving.
struct NovelScrollStyle:Equatable {
  var size:CGFloat;var family:String;var bold:Bool;var justified:Bool
  var spacing:CGFloat;var leading:CGFloat;var gap:CGFloat;var indent:Bool
  var theme:String;var dark:Bool
  fileprivate func attributes(_ ink:CGColor)->[NSAttributedString.Key:Any] {
    let weight:ReadingFont.Weight=bold ? .bold:.regular
    let font:ReadingFont
    switch family {
    case "system":font = .systemFont(ofSize:size,weight:weight)
    case "monospace":font = .monospacedSystemFont(ofSize:size,weight:weight)
    default:font=ReadingFont(name:bold ? "TimesNewRomanPS-BoldMT":"TimesNewRomanPSMT",size:size) ?? .systemFont(ofSize:size,weight:weight)
    }
    let p=NSMutableParagraphStyle()
    p.alignment=justified ? .justified:.natural
    p.baseWritingDirection = .natural
    p.paragraphSpacing=gap;p.firstLineHeadIndent=indent ? size*2:0
    p.minimumLineHeight=size*leading
    #if os(iOS)
    let color=ReadingColor(cgColor:ink)
    #else
    let color=ReadingColor(cgColor:ink) ?? .textColor
    #endif
    return [.font:font,.foregroundColor:color,.paragraphStyle:p,.kern:spacing]
  }
}

struct NovelScrollingText {
  let text:NSString
  let anchor:Int32
  let style:NovelScrollStyle
  let paper:CGColor
  let ink:CGColor
  let moved:(Int32)->Void
  let toggle:()->Void
  let tapPages:Bool
  let animate:Bool
  let autoSpeed:Double?
  let stopAuto:()->Void
}

/// Never jump a whole suspended interval. Report the original text anchor periodically, not every pixel.
struct NovelScrollStep {
  var last:TimeInterval
  var report:TimeInterval
  mutating func tick(now:TimeInterval,speed:Double)->(CGFloat,Bool) {
    let elapsed=min(0.12,max(0,now-last));last=now
    let due=now-report>=0.45
    if due{report=now}
    return (CGFloat(elapsed*min(100,max(10,speed))),due)
  }
}

@MainActor private final class NovelScrollClock {
  private var task:Task<Void,Never>?
  private var rate:Double?
  func stop(){rate=nil;task?.cancel();task=nil}
  func update(_ speed:Double?,advance:@escaping(CGFloat,Bool)->Bool,ended:@escaping()->Void){
    guard speed != rate else{return}
    stop();guard let speed,speed.isFinite else{return};rate=speed
    task=Task{ @MainActor [weak self] in
      let start=ProcessInfo.processInfo.systemUptime
      var step=NovelScrollStep(last:start,report:start)
      while !Task.isCancelled {
        do{try await Task.sleep(nanoseconds:40_000_000)}catch{return}
        guard !Task.isCancelled else{return}
        let (distance,report)=step.tick(now:ProcessInfo.processInfo.systemUptime,speed:speed)
        if !advance(distance,report){self?.stop();ended();return}
      }
    }
  }
}

/// UIScreen has no window-only brightness. Never override on behalf of two active reader windows;
/// leave a later Control Center adjustment alone when relinquishing the lease.
struct NovelBrightnessLease {
  private var original:Double?
  private var last:Double?
  private var requested:Double?
  mutating func change(request:Double?,actual:Double)->Double?{
    guard let request,request.isFinite,(0...1).contains(request) else {
      defer{original=nil;last=nil;requested=nil}
      guard let original,let last,abs(actual-last)<0.012 else{return nil}
      return original
    }
    guard request != requested else{return nil}
    if original == nil || last.map({abs(actual-$0)>=0.012})==true{original=actual}
    last=request;requested=request;return request
  }
}

#if os(iOS)
@MainActor struct NovelScreenBrightness:UIViewRepresentable {
  let request:Double?
  let availability:(Bool)->Void
  @MainActor final class Probe:UIView {
    private var state=NovelBrightnessLease()
    private weak var managed:UIScreen?
    private var available:Bool?
    var request:Double?
    var changed:((Bool)->Void)?
    override init(frame:CGRect){
      super.init(frame:frame);isUserInteractionEnabled=false
      for name in [UIScene.didActivateNotification,UIScene.willDeactivateNotification,UIScene.didEnterBackgroundNotification,UIScene.didDisconnectNotification]{
        NotificationCenter.default.addObserver(self,selector:#selector(changing),name:name,object:nil)
      }
    }
    required init?(coder:NSCoder){nil}
    deinit{NotificationCenter.default.removeObserver(self)}
    @objc func changing(){Task{@MainActor [weak self] in self?.refresh()}}
    override func didMoveToWindow(){super.didMoveToWindow();refresh()}
    func releaseScreen(){
      if let screen=managed,let restore=state.change(request:nil,actual:Double(screen.brightness)){screen.brightness=CGFloat(restore)}
      managed=nil
    }
    func refresh(){
      let scene=window?.windowScene
      let active=UIApplication.shared.connectedScenes.compactMap{$0 as? UIWindowScene}.filter{
        $0.activationState == .foregroundActive && $0.screen === scene?.screen
      }
      let eligible=scene?.screen === UIScreen.main && scene?.activationState == .foregroundActive && active.count==1
      if available != eligible{
        available=eligible
        Task{@MainActor [weak self] in guard let self,self.available==eligible else{return};self.changed?(eligible)}
      }
      guard eligible,let screen=scene?.screen,let request else{releaseScreen();return}
      if managed !== screen{releaseScreen();managed=screen}
      if let next=state.change(request:request,actual:Double(screen.brightness)){screen.brightness=CGFloat(next)}
    }
  }
  func makeUIView(context:Context)->Probe{Probe(frame:.zero)}
  func updateUIView(_ view:Probe,context:Context){view.changed=availability;view.request=request;view.refresh()}
  static func dismantleUIView(_ view:Probe,coordinator:()){view.changed=nil;view.request=nil;view.releaseScreen()}
}
#endif

/// An acknowledgement of a user scroll is not a new programmatic seek.
struct NovelScrollAnchorGate {
  private(set) var requested:Int32?
  private var reported:[Int32]=[]
  mutating func report(_ value:Int32)->Bool {
    guard reported.last != value, !(reported.isEmpty && requested==value) else{return false}
    reported.append(value)
    if reported.count>24{reported.removeFirst(reported.count-24)}
    return true
  }
  mutating func shouldSeek(_ value:Int32,reflow:Bool)->Bool {
    if reflow {requested=value;reported=[];return true}
    guard requested != value else{return false}
    requested=value
    if let i=reported.lastIndex(of:value){reported.removeFirst(i+1);return false}
    reported=[];return true
  }
}

#if os(iOS)
extension NovelScrollingText:UIViewRepresentable {
  @MainActor final class Coordinator:NSObject,UITextViewDelegate,UIGestureRecognizerDelegate {
    var owner:NovelScrollingText
    var style:NovelScrollStyle?
    var identity:NSString?
    var gate=NovelScrollAnchorGate()
    var width:CGFloat=0
    var delivery:Task<Void,Never>?
    private let autoClock=NovelScrollClock()
    func stop(){autoClock.stop();delivery?.cancel()}
    init(_ parent:NovelScrollingText){owner=parent}
    func userLocation(_ v:UITextView) {
      let lm=v.layoutManager, tc=v.textContainer
      guard lm.numberOfGlyphs>0 else{return}
      let point=CGPoint(x:tc.lineFragmentPadding+0.5,y:max(0,v.contentOffset.y+v.adjustedContentInset.top-v.textContainerInset.top+0.5))
      let glyph=lm.glyphIndex(for:point,in:tc)
      let line=lm.lineFragmentUsedRect(forGlyphAt:min(glyph,lm.numberOfGlyphs-1),effectiveRange:nil)
      let visible=lm.glyphRange(forBoundingRect:line,in:tc)
      let char=lm.characterRange(forGlyphRange:visible,actualGlyphRange:nil).location
      let safe=Int32(clamping:min(owner.text.length,max(0,char)))
      if gate.report(safe){owner.moved(safe)}
    }
    func scrollViewWillBeginDragging(_ s:UIScrollView){if owner.autoSpeed != nil{autoClock.stop();owner.stopAuto()}}
    func scrollViewDidScroll(_ s:UIScrollView){
      guard (s.isDragging || s.isDecelerating),let v=s as? UITextView else{return}
      delivery?.cancel()
      delivery=Task{@MainActor [weak self,weak v] in
        try? await Task.sleep(nanoseconds:180_000_000)
        guard !Task.isCancelled,let v else{return};self?.userLocation(v)
      }
    }
    func scrollViewDidEndDragging(_ s:UIScrollView,willDecelerate d:Bool){if !d,let v=s as? UITextView{delivery?.cancel();userLocation(v)}}
    func scrollViewDidEndDecelerating(_ s:UIScrollView){if let v=s as? UITextView{userLocation(v)}}
    func scrollViewDidScrollToTop(_ s:UIScrollView){if let v=s as? UITextView{userLocation(v)}}
    func gestureRecognizer(_ gestureRecognizer:UIGestureRecognizer,shouldRecognizeSimultaneouslyWith otherGestureRecognizer:UIGestureRecognizer)->Bool{true}
    @objc func tapped(_ tap:UITapGestureRecognizer){
      guard let v=tap.view as? UITextView,v.selectedRange.length==0 else{return}
      if owner.autoSpeed != nil{autoClock.stop();owner.stopAuto()}
      let fraction=(tap.location(in:v).x-v.bounds.minX)/max(1,v.bounds.width)
      guard owner.tapPages,fraction<0.25 || fraction>0.75 else{owner.toggle();return}
      let forward=v.effectiveUserInterfaceLayoutDirection == .rightToLeft ? fraction<0.25:fraction>0.75
      let low = -v.adjustedContentInset.top
      let high = max(low,v.contentSize.height-v.bounds.height+v.adjustedContentInset.bottom)
      let next=min(high,max(low,v.contentOffset.y + (forward ? 1 : -1)*max(1,v.bounds.height*0.9)))
      guard abs(next-v.contentOffset.y)>0.5 else{return}
      v.setContentOffset(CGPoint(x:v.contentOffset.x,y:next),animated:owner.animate)
      if !owner.animate{userLocation(v)}
    }
    func scrollViewDidEndScrollingAnimation(_ scroll:UIScrollView){if let v=scroll as? UITextView{userLocation(v)}}
    func update(_ v:UITextView,_ next:NovelScrollingText){
      owner=next
      autoClock.update(next.autoSpeed,advance:{[weak self,weak v] distance,report in
        guard let self,let v,v.window != nil,v.selectedRange.length==0,!v.isDragging else{return false}
        let high=max(-v.adjustedContentInset.top,v.contentSize.height-v.bounds.height+v.adjustedContentInset.bottom)
        let y=min(high,v.contentOffset.y+distance)
        if y<=v.contentOffset.y+0.01{self.userLocation(v);return false}
        v.setContentOffset(CGPoint(x:v.contentOffset.x,y:y),animated:false)
        if report{self.userLocation(v)}
        return true
      },ended:{[weak self] in self?.owner.stopAuto()})
      let changed=identity !== next.text || style != next.style
      if changed {
        identity=next.text;style=next.style
        v.attributedText=NSAttributedString(string:next.text as String,attributes:next.style.attributes(next.ink))
        v.backgroundColor=UIColor(cgColor:next.paper)
      }
      guard v.bounds.width>1 else{return}
      let resized=width != v.bounds.width;width=v.bounds.width
      guard gate.shouldSeek(next.anchor,reflow:changed || resized) else{return}
      guard next.text.length>0 else{return}
      let char=min(next.text.length-1,max(0,Int(next.anchor)))
      let m=v.layoutManager,rg=m.glyphRange(forCharacterRange:NSRange(location:char,length:1),actualCharacterRange:nil)
      m.ensureLayout(forGlyphRange:rg)
      let rect=m.lineFragmentRect(forGlyphAt:rg.location,effectiveRange:nil)
      let hi=max(-v.adjustedContentInset.top,v.contentSize.height-v.bounds.height+v.adjustedContentInset.bottom)
      let y=min(hi,max(-v.adjustedContentInset.top,rect.minY+v.textContainerInset.top-v.adjustedContentInset.top))
      v.setContentOffset(CGPoint(x:0,y:y),animated:false)
    }
  }
  func makeCoordinator()->Coordinator{Coordinator(self)}
  func makeUIView(context:Context)->UITextView {
    let v=UITextView();v.isEditable=false;v.isSelectable=false;v.isScrollEnabled=true;v.delegate=context.coordinator;v.textContainerInset = .zero
    v.textContainer.lineFragmentPadding=0
    let tap=UITapGestureRecognizer(target:context.coordinator,action:#selector(Coordinator.tapped(_:)));tap.cancelsTouchesInView=false;tap.delegate=context.coordinator;v.addGestureRecognizer(tap)
    v.accessibilityIdentifier="novel-native-scroll";return v
  }
  func updateUIView(_ v:UITextView,context:Context){context.coordinator.update(v,self)}
  static func dismantleUIView(_ v:UITextView,coordinator:Coordinator){coordinator.stop();v.delegate=nil}
}
#elseif os(macOS)
extension NovelScrollingText:NSViewRepresentable {
  @MainActor final class Coordinator:NSObject {
    var owner:NovelScrollingText;var style:NovelScrollStyle?;var identity:NSString?
    var gate=NovelScrollAnchorGate();var width:CGFloat=0
    private let autoClock=NovelScrollClock()
    func stop(){autoClock.stop()}
    @objc func manualScroll(_ n:Notification){if owner.autoSpeed != nil{autoClock.stop();owner.stopAuto()}}
    init(_ owner:NovelScrollingText){self.owner=owner}
    @objc func stopped(_ n:Notification){
      guard let scroll=n.object as? NSScrollView,let v=scroll.documentView as? NSTextView,let lm=v.layoutManager,let tc=v.textContainer,lm.numberOfGlyphs>0 else{return}
      let p=CGPoint(x:1,y:max(0,scroll.contentView.bounds.minY-v.textContainerOrigin.y+0.5))
      let g=min(lm.numberOfGlyphs-1,lm.glyphIndex(for:p,in:tc))
      var r=NSRange();_=lm.lineFragmentUsedRect(forGlyphAt:g,effectiveRange:&r)
      let index=Int32(clamping:lm.characterRange(forGlyphRange:r,actualGlyphRange:nil).location)
      if gate.report(index){owner.moved(index)}
    }
    @objc func tapped(_ click:NSClickGestureRecognizer){
      guard let s=click.view as? NSScrollView,let v=s.documentView as? NSTextView,v.selectedRange().length==0 else{return}
      if owner.autoSpeed != nil{autoClock.stop();owner.stopAuto()}
      let clip=s.contentView
      let part=(click.location(in:clip).x-clip.bounds.minX)/max(1,clip.bounds.width)
      guard owner.tapPages,part<0.25 || part>0.75 else{owner.toggle();return}
      let forward = v.userInterfaceLayoutDirection == .rightToLeft ? part<0.25:part>0.75
      let proposed=clip.bounds.offsetBy(dx:0,dy:(forward ? 1 : -1)*max(1,clip.bounds.height*0.9))
      let target=clip.constrainBoundsRect(proposed).origin
      guard abs(target.y-clip.bounds.origin.y)>0.5 else{return}
      if owner.animate {
        NSAnimationContext.runAnimationGroup({ context in
          context.duration=0.16; clip.animator().setBoundsOrigin(target)
        },completionHandler:{ [weak self,weak s] in
          Task{@MainActor in if let s,s.window != nil{self?.stopped(Notification(name:NSScrollView.didEndLiveScrollNotification,object:s))}}
        })
      } else {
        clip.scroll(to:target);s.reflectScrolledClipView(clip);stopped(Notification(name:NSScrollView.didEndLiveScrollNotification,object:s))
      }
    }
    func update(_ s:NSScrollView,_ next:NovelScrollingText){
      owner=next
      autoClock.update(next.autoSpeed,advance:{[weak self,weak s] distance,report in
        guard let self,let s,s.window != nil,let v=s.documentView as? NSTextView,v.selectedRange().length==0 else{return false}
        let c=s.contentView
        let target=c.constrainBoundsRect(c.bounds.offsetBy(dx:0,dy:distance)).origin
        let note=Notification(name:NSScrollView.didEndLiveScrollNotification,object:s)
        if target.y<=c.bounds.origin.y+0.01{self.stopped(note);return false}
        c.scroll(to:target);s.reflectScrolledClipView(c)
        if report{self.stopped(note)}
        return true
      },ended:{[weak self] in self?.owner.stopAuto()})
      guard let v=s.documentView as? NSTextView,let lm=v.layoutManager else{return}
      let changed=identity !== next.text || style != next.style
      if changed {
        identity=next.text;style=next.style
        v.textStorage?.setAttributedString(NSAttributedString(string:next.text as String,attributes:next.style.attributes(next.ink)))
        v.backgroundColor=NSColor(cgColor:next.paper) ?? .textBackgroundColor
      }
      let w=s.contentSize.width;guard w>1 else{return};let resized=width != w;width=w
      guard gate.shouldSeek(next.anchor,reflow:changed || resized),next.text.length>0 else{return}
      let rg=lm.glyphRange(forCharacterRange:NSRange(location:min(next.text.length-1,max(0,Int(next.anchor))),length:1),actualCharacterRange:nil)
      lm.ensureLayout(forGlyphRange:rg)
      let rect=lm.lineFragmentRect(forGlyphAt:rg.location,effectiveRange:nil)
      s.contentView.scroll(to:CGPoint(x:0,y:max(0,rect.minY+v.textContainerOrigin.y)))
      s.reflectScrolledClipView(s.contentView)
    }
  }
  func makeCoordinator()->Coordinator{Coordinator(self)}
  func makeNSView(context:Context)->NSScrollView{
    let s=NSTextView.scrollableTextView();guard let v=s.documentView as? NSTextView else{return s}
    v.isEditable=false;v.isSelectable=true;v.textContainerInset = .zero;v.textContainer?.lineFragmentPadding=0
    s.setAccessibilityIdentifier("novel-native-scroll")
    let click=NSClickGestureRecognizer(target:context.coordinator,action:#selector(Coordinator.tapped(_:)))
    click.delaysPrimaryMouseButtonEvents=false;s.addGestureRecognizer(click)
    NotificationCenter.default.addObserver(context.coordinator,selector:#selector(Coordinator.stopped(_:)),name:NSScrollView.didEndLiveScrollNotification,object:s)
    NotificationCenter.default.addObserver(context.coordinator,selector:#selector(Coordinator.manualScroll(_:)),name:NSScrollView.willStartLiveScrollNotification,object:s)
    return s
  }
  func updateNSView(_ s:NSScrollView,context:Context){context.coordinator.update(s,self)}
  static func dismantleNSView(_ nsView:NSScrollView,coordinator:Coordinator){coordinator.stop();NotificationCenter.default.removeObserver(coordinator)}
}
#endif
