// Only linked by tests/viewport.py. Input events stay within the test SDL process.
using System;
using System.Runtime.InteropServices;
using P=System.IntPtr;

partial class Viewer {
    [DllImport(S)] static extern void SDL_SetModState(ushort mods);
    [DllImport(S)] static extern byte SDL_PushEvent(P ev);
    [DllImport(S)] static extern P SDL_RenderReadPixels(P renderer,P rect);
    [DllImport(S)] static extern byte SDL_SaveBMP(P surface,string file);
    [DllImport(S)] static extern void SDL_DestroySurface(P surface);
    static int testFrame,sequence;
    static void CheckView(Rect dest,int w,int h){
        if(!fresh)return;
        if(testFrame++%20==0)sequence++;
        int n=(testFrame-1)%20;
        if(n!=5&&n!=8&&n!=11&&n!=14&&n!=17)return;
        string label="check-"+sequence+"-"+n;
        P surface=SDL_RenderReadPixels(renderer,P.Zero);
        if(surface==P.Zero)throw new Exception("Test readback failed");
        Check(SDL_SaveBMP(surface,label+".bmp"));SDL_DestroySurface(surface);
        Console.WriteLine("VIEW "+label+" "+w+" "+h+" "+dest.x+" "+dest.y+" "+dest.w+" "+dest.h);
        if(n==17){SDL_SetModState(0);return;}
        int lw,lh;Check(SDL_GetWindowSize(window,out lw,out lh));
        var ev=Marshal.AllocHGlobal(160);
        try {
            Marshal.Copy(new byte[160],0,ev,160);
            SDL_SetModState(0x40);
            if(n==5||n==8){
                Marshal.WriteInt32(ev,0,0x403);
                Marshal.Copy(new float[]{n==5?3f:-1f,0,lw*.38f,lh*.57f},0,P.Add(ev,28),4);
            }else{
                Marshal.WriteInt32(ev,0,0x300);
                Marshal.WriteInt32(ev,28,n==11?'0':'1');
                Marshal.WriteInt16(ev,32,0x40);
            }
            Check(SDL_PushEvent(ev));
        }finally{Marshal.FreeHGlobal(ev);}
    }
}
