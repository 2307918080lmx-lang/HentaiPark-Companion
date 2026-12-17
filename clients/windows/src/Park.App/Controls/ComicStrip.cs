using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Park.Core.Models;
using Park.Core.Configuration;

namespace Park.App.Controls;

internal sealed class ComicStrip : ListView
{
    private readonly IReadOnlyList<ChapterPage> pages;
    private readonly Action<int> pageChanged;
    private readonly Func<ChapterPage,Image,TextBlock,Task> show;
    private readonly Func<ChapterPage, MenuFlyout> pageMenu;
    private ScrollViewer? scroller;
    private int requested;
    private bool reachedRequested;
    private double lastExtent = -1;
    private bool repositionQueued;

    internal ComicStrip(IReadOnlyList<ChapterPage> pages,int page,Func<ChapterPage,Image,TextBlock,Task> show,Action<int> pageChanged,Func<ChapterPage,MenuFlyout> pageMenu)
    {
        this.pages=pages;
        this.show=show;
        this.pageChanged=pageChanged;
        this.pageMenu=pageMenu;
        requested=page;
        SelectionMode=ListViewSelectionMode.None;
        HorizontalContentAlignment=HorizontalAlignment.Stretch;
        ItemTemplate=(DataTemplate)XamlReader.Load("""
            <DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                <Grid MinHeight="320" MaxWidth="980"><Image Stretch="Uniform" HorizontalAlignment="Stretch" />
                    <TextBlock HorizontalAlignment="Center" VerticalAlignment="Center" />
                </Grid>
            </DataTemplate>
            """);
        ContainerContentChanging+=BindPage;
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler((_, _) => requested = -1), true);
        AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            for (var element = args.OriginalSource as DependencyObject; element != null && element != this; element = VisualTreeHelper.GetParent(element))
            {
                if (element is ScrollBar) { requested = -1; break; }
            }
        }), true);
        ItemsSource=pages;
        Loaded+=(_,_)=>{
            scroller=FindScroll(this);
            if(scroller!=null) {
                scroller.ViewChanged+=OnScrolled;
                scroller.DirectManipulationStarted+=OnManipulationStarted;
            }
            MoveTo(page);
        };
        Unloaded+=(_,_)=>{
            if(scroller!=null) {
                scroller.ViewChanged-=OnScrolled;
                scroller.DirectManipulationStarted-=OnManipulationStarted;
            }
            scroller=null;
        };
    }

    private static ScrollViewer? FindScroll(DependencyObject parent)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is ScrollViewer scroll)return scroll;
            if(FindScroll(child) is {} nested)return nested;
        }
        return null;
    }

    private void BindPage(ListViewBase sender,ContainerContentChangingEventArgs args)
    {
        if(args.ItemContainer.ContentTemplateRoot is not Grid panel) {
            if(!args.InRecycleQueue && args.Phase==0)args.RegisterUpdateCallback(BindPage);
            return;
        }
        var img=(Image)panel.Children[0];
        panel.Margin = new Thickness(0, 0, 0, AppSettings.Instance.ReaderGap);
        var error=(TextBlock)panel.Children[1];
        error.Text=string.Empty;
        img.Source=null;
        img.Tag=args.InRecycleQueue ? null : args.Item;
        panel.ContextFlyout?.Hide();
        panel.ContextFlyout=null;
        if(args.InRecycleQueue || args.Item is not ChapterPage page)return;
        panel.ContextFlyout=pageMenu(page);
        // 解码请求拥有独立的 Image。复用容器后，晚到的页面不能替换新图片。
        _=LoadPage(page,img,error);
        args.Handled=true;
    }

    private async Task LoadPage(ChapterPage page,Image target,TextBlock error)
    {
        var buffer=new Image();
        var message=new TextBlock();
        await show(page,buffer,message);
        if(ReferenceEquals(target.Tag,page)) {
            target.Source=buffer.Source;
            error.Text=message.Text;
        }
    }

    internal void MoveTo(int page)
    {
        requested=page;
        reachedRequested=false;
        ScrollIntoView(pages[page],ScrollIntoViewAlignment.Leading);
    }

    internal void ScrollViewport(int direction)
    {
        if (scroller is null || scroller.ViewportHeight <= 0) return;
        requested = -1;
        var offset = scroller.VerticalOffset + direction * scroller.ViewportHeight * 0.8;
        var animate = AppSettings.Instance.ReaderAnimate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;
        scroller.ChangeView(null, Math.Clamp(offset, 0, scroller.ScrollableHeight), null, !animate);
    }

    private void OnManipulationStarted(object? sender, object args) => requested = -1;

    private void OnScrolled(object? sender,ScrollViewerViewChangedEventArgs args)
    {
        if(args.IsIntermediate || ItemsPanelRoot is not ItemsStackPanel panel || panel.FirstVisibleIndex<0)return;
        int index=panel.FirstVisibleIndex;
        double extent = scroller?.ScrollableHeight ?? 0;
        bool layoutChanged = Math.Abs(extent - lastExtent) > 0.5;
        lastExtent = extent;
        if(requested>=0) {
            // 图片解码可能连续改变可视范围。明确选择的页在用户滚动前仍是续读位置。
            if(index<=requested && requested<=panel.LastVisibleIndex) {
                reachedRequested=true;
                index=requested;
            } else if(layoutChanged || !reachedRequested) {
                reachedRequested = false;
                if (!repositionQueued) {
                    repositionQueued = true;
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
                        repositionQueued = false;
                        if (requested >= 0 && IsLoaded) ScrollIntoView(pages[requested], ScrollIntoViewAlignment.Leading);
                    });
                }
                return;
            } else {
                requested=-1;
            }
        }
        else if(scroller is { ScrollableHeight: > 0 } && scroller.VerticalOffset >= scroller.ScrollableHeight - 1)
            index=pages.Count-1;
        pageChanged(index);
    }
}
