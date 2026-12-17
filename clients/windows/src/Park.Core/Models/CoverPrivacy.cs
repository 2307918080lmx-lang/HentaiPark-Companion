namespace Park.Core.Models;

/// <summary>封面像素只在内存生成。先面积池化成小网格，再做两次平滑，不把原大图绑定到隐私预览。</summary>
public static class CoverPrivacy
{
    public const int Edge=8;
    public static (int Width,int Height) Size(int width,int height){
        if(width<=0||height<=0)throw new InvalidDataException();
        double scale=Math.Min(1d,Edge/(double)Math.Max(width,height));
        return(Math.Max(1,(int)Math.Round(width*scale)),Math.Max(1,(int)Math.Round(height*scale)));
    }
    public static (int Width,int Height,byte[] Pixels) Filter(byte[] bgra,int width,int height){
        if(width<=0||height<=0||bgra.LongLength!=(long)width*height*4)throw new InvalidDataException();
        var (w,h)=Size(width,height);var small=new byte[w*h*4];var sums=new long[small.Length];var count=new int[w*h];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++){
            int tile=(int)((long)y*h/height)*w+(int)((long)x*w/width);int i=(y*width+x)*4;
            count[tile]++;for(int c=0;c<4;c++)sums[tile*4+c]+=bgra[i+c];
        }
        for(int i=0;i<small.Length;i++)small[i]=(byte)(sums[i]/count[i/4]);
        for(int pass=0;pass<2;pass++){
            var next=new byte[small.Length];
            for(int y=0;y<h;y++)for(int x=0;x<w;x++)for(int c=0;c<4;c++){
                int sum=0,n=0;
                for(int yy=Math.Max(0,y-1);yy<=Math.Min(h-1,y+1);yy++)for(int xx=Math.Max(0,x-1);xx<=Math.Min(w-1,x+1);xx++){sum+=small[(yy*w+xx)*4+c];n++;}
                next[(y*w+x)*4+c]=(byte)(sum/n);
            }
            small=next;
        }
        return(w,h,small);
    }
}

/// <summary>所有请求均绑定到本图的显示代数；开关往返也不接受旧原图。</summary>
public sealed class CoverPrivacySlot(bool forced)
{
    public readonly record struct Ticket(long Generation,bool Blurred);
    private long generation;
    public Ticket Begin(bool enabled)=>new(Interlocked.Increment(ref generation),forced||enabled);
    public Ticket Begin(bool enabled,Action clear){
        var ticket=Begin(enabled);clear();return ticket;
    }
    public void Invalidate()=>Interlocked.Increment(ref generation);
    public bool CanPublish(Ticket ticket,bool enabled)=>ticket.Generation==Interlocked.Read(ref generation)&&ticket.Blurred==(forced||enabled);
    public void Publish(Ticket ticket,bool enabled,Action assign){if(CanPublish(ticket,enabled))assign();}
}