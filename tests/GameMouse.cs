using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

// WinUAE's screenshot command reads only the guest render target. The test
// observes in-game movement independently of the visible Windows pointer.
internal sealed class GameMouse : IDisposable
{
    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    readonly NamedPipeClientStream pipe;
    readonly string folder;
    readonly bool trainer;
    int step=-2;
    Point start, far;
    public bool Passed { get; private set; }

    public GameMouse(Process child,string root,bool trainer)
    {
        folder=root;
        this.trainer=trainer;
        using var log=new StreamReader(File.Open(Path.Combine(root,"winuaelog.txt"),
            FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
        var match=Regex.Match(log.ReadToEnd(),@"IPC: Named Pipe '\\\\\.\\pipe\\(WinUAE(?:_\d+)?)' open");
        if (!match.Success) throw new IOException("Missing WinUAE IPC endpoint in session log.");
        pipe=new NamedPipeClientStream(".",match.Groups[1].Value,PipeDirection.InOut,PipeOptions.Asynchronous);
        try
        {
            pipe.Connect(2000);
            if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out uint pid) || pid!=child.Id)
                throw new IOException("WinUAE IPC does not belong to this test.");
        }
        catch
        {
            pipe.Dispose();
            throw;
        }
    }

    public void Dispose() => pipe.Dispose();

    Point? Observe(int left,int top,int scale)
    {
        using var timeout=new CancellationTokenSource(2000);
        pipe.WriteAsync("DBG sc\0"u8.ToArray(),timeout.Token).AsTask().GetAwaiter().GetResult();
        // The reply signals completion. The screenshot itself is the result.
        if (pipe.ReadAsync(new byte[256],timeout.Token).AsTask().GetAwaiter().GetResult()==0)
            throw new IOException("WinUAE closed the screenshot pipe.");
        string file=Directory.GetFiles(folder,"*_???.png").Single();
        try
        {
            using var raster=new Bitmap(file);
            if (left<0 || top<0 || left+320*scale>raster.Width || top+200*scale>raster.Height) return null;
            int Color(int x,int y) => raster.GetPixel(left+x*scale,top+y*scale).ToArgb()&0xffffff;
            if (trainer)
            {
                // Super Wonderboy's FLASHTRO trainer highlights a line of
                // red/orange text instead of displaying a mouse sprite.
                for (int row=0;row<7;row++)
                {
                    int count=0;
                    for (int x=43;x<=274;x++)
                    {
                        int rgb=Color(x,121+10*row);
                        if ((rgb>>16)>180 && (rgb&255)<100) ++count;
                    }
                    if (count>12) return new Point(0,row);
                }
                return null;
            }
            // North & South. Wait for the center three flags, then locate
            // the white outline and black interior of the guest arrow.
            if (Color(100,174)!=0xee0044 || Color(160,170)!=0 || Color(230,174)!=0xeeee22) return null;
            for (int y=0;y<195;y++)
                for (int x=0;x<318;x++)
                    if (Color(x,y)==0xffffff && Color(x,y+5)==0xffffff &&
                        Color(x+1,y+1)==0 && Color(x+2,y+5)==0) return new Point(x,y);
            return null;
        }
        finally { File.Delete(file); }
    }

    // Called at 200 ms intervals. Anchor near the upper left and wait two
    // ticks before sampling so the initial desktop cursor position is immaterial.
    public bool Tick(int left,int top,int scale,Action<int,int> move)
    {
        void Move(int i)
        {
            if (trainer) move(58*scale,(50+3*i)*scale);
            else move((12+12*i)*scale,(8+5*i)*scale);
        }
        const int steps=12, reverse=steps+1, finish=reverse*2;
        if (step is -2 or 0 or reverse or finish)
        {
            var sample=Observe(left,top,scale);
            if (sample==null) return false;
            var p=sample.Value;
            if (step==-2) Move(0);
            else Console.WriteLine(trainer ? $"FLASHTRO menu row {p.Y+1} ({scale}x)" :
                $"North & South guest arrow at {p} ({scale}x)");
            if (step==0) start=p;
            if (step==reverse) far=p;
            if (step==finish)
            {
                Passed=trainer ? far.Y>start.Y && far.Y>p.Y :
                    far.X-start.X>40 && far.Y-start.Y>15 && far.X-p.X>40 && far.Y-p.Y>15;
                return true;
            }
        }
        // The physical mouse can be outside the window, so TrackMouseEvent
        // can send WM_MOUSELEAVE between ticks. Queue both ends of each move.
        if (step>=0 && step!=steps && step!=finish-1)
        {
            int i=step<reverse ? step : steps-(step-reverse);
            Move(i);
            Move(i+(step<reverse ? 1 : -1));
        }
        ++step;
        return false;
    }
}
