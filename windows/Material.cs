using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

// One clockwise lap follows distance around the perimeter, including the
// corners. Geometry, GDI handles and the dirty region live for one connection.
sealed class ConnectionRail : IDisposable {
    const int Steps=2048, Bands=64, Step=8;
    readonly PointF[] ring=new PointF[Steps];
    readonly PointF[] piece=new PointF[Step+1],tail=new PointF[Bands*Step+1],tip=new PointF[20];
    readonly Pen[] ink=new Pen[Bands];
    readonly Pen track,halo,glint,bloom;
    readonly GraphicsPath outline;
    internal readonly Region Border;
    internal readonly Size Size;
    internal readonly float Scale;
    static Pen Stroke(Color color,float width){
        return new Pen(color,width){StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round};
    }
    internal ConnectionRail(Size size,float scale){
        Size=size;Scale=scale;
        float d=5*scale;
        var box=new RectangleF(d,d,size.Width-2*d,size.Height-2*d);
        outline=M.Round(box,19*scale);
        Border=new Region(new Rectangle(Point.Empty,size));
        int side=(int)Math.Ceiling(13*scale);
        if(size.Width>2*side && size.Height>2*side)
            Border.Exclude(new Rectangle(side,side,size.Width-2*side,size.Height-2*side));
        using(var curve=(GraphicsPath)outline.Clone()){
            curve.Flatten(null,.06f);
            var path=curve.PathPoints;
            var along=new double[path.Length+1];
            for(int j=0;j<path.Length;j++){
                PointF a=path[j],b=path[(j+1)%path.Length];
                double x=a.X-b.X,y=a.Y-b.Y;
                along[j+1]=along[j]+Math.Sqrt(x*x+y*y);
            }
            int seg=0;
            for(int i=0;i<Steps;i++){
                double at=along[path.Length]*i/Steps;
                while(seg<path.Length-1&&along[seg+1]<=at)seg++;
                float t=(float)((at-along[seg])/Math.Max(1e-6,along[seg+1]-along[seg]));
                PointF a=path[seg],b=path[(seg+1)%path.Length];
                ring[i]=new PointF(a.X+t*(b.X-a.X),a.Y+t*(b.Y-a.Y));
            }
        }
        track=Stroke(Color.FromArgb(199,179,241),2.7f*scale);
        halo=Stroke(Color.FromArgb(34,125,64,239),8.6f*scale);
        bloom=Stroke(Color.FromArgb(45,117,64,229),6.1f*scale);
        glint=Stroke(Color.FromArgb(235,225,255),1.45f*scale);
        for(int i=0;i<Bands;i++){
            double x=(i+1.0)/Bands,t=x*x*(3-2*x);
            ink[i]=Stroke(Color.FromArgb(199-(int)(93*t),179-(int)(125*t),241-(int)(13*t)),
                          (float)(2.7+1.8*t)*scale);
        }
    }
    void CopyPoints(PointF[] dest,int start){
        start&=Steps-1;
        int first=Math.Min(dest.Length,Steps-start);
        Array.Copy(ring,start,dest,0,first);
        if(first<dest.Length)Array.Copy(ring,0,dest,first,dest.Length-first);
    }
    internal void Draw(Graphics g,double phase){
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.DrawPath(track,outline);
        int head=(int)Math.Round((phase+.185)*Steps);
        for(int arm=0;arm<2;arm++,head+=Steps/2){
            int start=head-Bands*Step;
            CopyPoints(tail,start);
            g.DrawLines(halo,tail);g.DrawLines(bloom,tail);
            for(int i=0;i<Bands;i++){
                CopyPoints(piece,start+Step*i);
                g.DrawLines(ink[i],piece);
            }
            CopyPoints(tip,head-tip.Length-2);
            g.DrawLines(glint,tip);
        }
    }
    public void Dispose(){
        foreach(Pen p in ink)p.Dispose();
        track.Dispose();halo.Dispose();glint.Dispose();bloom.Dispose();outline.Dispose();Border.Dispose();
    }
}

static class M {
    // Use the same anti-aliased rendering for labels, buttons and wheels.
    public static void Draw(Graphics g,string value,Font font,Rectangle bounds,Color color,TextFormatFlags flags){
        using(var format=new StringFormat(StringFormatFlags.NoWrap)){
            format.Alignment=(flags&TextFormatFlags.HorizontalCenter)!=0?StringAlignment.Center:
                (flags&TextFormatFlags.Right)!=0?StringAlignment.Far:StringAlignment.Near;
            format.LineAlignment=StringAlignment.Center;format.Trimming=StringTrimming.EllipsisCharacter;
            // Render outlines at the actual display DPI.
            var old=g.SmoothingMode;g.SmoothingMode=SmoothingMode.AntiAlias;
            float pixels=font.Unit==GraphicsUnit.Pixel?font.Size:font.SizeInPoints*g.DpiY/72f;
            using(var outline=new GraphicsPath())
            using(var brush=new SolidBrush(color)){
                outline.AddString(value,font.FontFamily,(int)font.Style,pixels,bounds,format);
                if(outline.PointCount==0){g.SmoothingMode=old;return;}
                // Center the visible glyphs, including CJK labels and tab captions.
                var ink=outline.GetBounds();
                float dx=(flags&TextFormatFlags.HorizontalCenter)!=0?bounds.Left+(bounds.Width-ink.Width)/2f-ink.Left:0;
                float dy=bounds.Top+(bounds.Height-ink.Height)/2f-ink.Top;
                var state=g.Save();g.TranslateTransform(dx,dy);
                g.FillPath(brush,outline);g.Restore(state);
            }
            g.SmoothingMode=old;
        }
    }
    public static readonly Color Live=Color.FromArgb(32,103,93),LiveBand=Color.FromArgb(212,237,230);
    public static Color Accent=Color.FromArgb(103,80,164), Deep=Color.FromArgb(33,0,93),
        Text=Color.FromArgb(29,27,32),Sub=Color.FromArgb(73,69,79),
        Hero=Color.FromArgb(234,221,255), Surface=Color.FromArgb(254,247,255),
        Sheet=Color.FromArgb(243,237,247),Tonal=Color.FromArgb(232,222,248),Outline=Color.FromArgb(121,116,126),Line=Color.FromArgb(202,196,208);
    public static GraphicsPath Round(RectangleF b,float radius){
        float d=Math.Min(2*radius,Math.Min(b.Width,b.Height));var p=new GraphicsPath();
        p.AddArc(b.X,b.Y,d,d,180,90);p.AddArc(b.Right-d,b.Y,d,d,270,90);
        p.AddArc(b.Right-d,b.Bottom-d,d,d,0,90);p.AddArc(b.X,b.Bottom-d,d,d,90,90);
        p.CloseFigure();return p;
    }
    public static void Fill(Graphics g,Color c,float x,float y,float w,float h,float r){
        using(var b=new SolidBrush(c))using(var p=Round(new RectangleF(x,y,w,h),r))g.FillPath(b,p);
    }
    public static Color Blend(Color a,Color b,float k){
        return Color.FromArgb((int)(a.R*(1-k)+b.R*k),(int)(a.G*(1-k)+b.G*k),(int)(a.B*(1-k)+b.B*k));
    }
    public static void Logo(Graphics g,float x,float y,float size,Color c){
        var old=g.Save();g.TranslateTransform(x,y);g.ScaleTransform(size/24f,size/24f);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var p=new Pen(c,2.1f)){p.StartCap=p.EndCap=LineCap.Round;
            using(var path=new GraphicsPath()){
                path.AddLine(2.5f,8,2.5f,6.5f);path.AddArc(2.5f,4,5,5,180,90);
                path.AddArc(16.5f,4,5,5,270,90);path.AddArc(16.5f,15,5,5,0,90);path.AddLine(19,20,14,20);
                g.DrawPath(p,path);
            }
            g.DrawArc(p,-6,11.5f,17,17,270,90);g.DrawArc(p,-1.8f,15.7f,8.6f,8.6f,270,90);
            using(var b=new SolidBrush(c))g.FillEllipse(b,1.2f,18.4f,2.9f,2.9f);
        }
        g.Restore(old);
    }
}
class Mark:Control{
    protected override void OnPaint(PaintEventArgs e){M.Logo(e.Graphics,0,0,Height,M.Accent);}
}
class PhoneMark:Control{
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;float k=Width/48f;
        g.SmoothingMode=SmoothingMode.AntiAlias;g.ScaleTransform(k,k);
        M.Fill(g,M.Surface,0,0,48,48,24);
        using(var p=new Pen(M.Accent,2)){
            using(var path=M.Round(new RectangleF(16,11,16,26),3))g.DrawPath(p,path);
            p.StartCap=p.EndCap=LineCap.Round;g.DrawLine(p,22,33,26,33);
        }
    }
}
class Card:Panel {
    public int Radius=25;
    public Card(){DoubleBuffered=true;}
    protected override void OnPaintBackground(PaintEventArgs e){
        var g=e.Graphics;g.Clear(Parent.BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        M.Fill(g,BackColor,0,0,Width,Height,Radius*g.DpiX/96f);
    }
}
class Pill:Button {
    bool hover,down;
    float amount,source,target;
    int started;
    readonly Timer fade=new Timer{Interval=15};
    void Animate(){
        if(IsDisposed||Disposing||!IsHandleCreated)return;
        source=amount;target=down?1f:hover?.42f:0f;
        started=Environment.TickCount;fade.Start();
    }
    protected override void Dispose(bool d){if(d)fade.Dispose();base.Dispose(d);}
    public bool Selected,ScanIcon;public int Segment;
    public Pill(){
        fade.Tick+=(s,e)=>{
            float t=Math.Min(1,Math.Max(0,(Environment.TickCount-started)/(down?85f:180f)));
            amount=source+(target-source)*(1-(float)Math.Pow(1-t,3));Invalidate();if(t>=1)fade.Stop();
        };
        DoubleBuffered=true;FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Cursor=Cursors.Hand;UseVisualStyleBackColor=false;
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Animate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=down=false;Animate();}
    protected override void OnMouseDown(MouseEventArgs e){base.OnMouseDown(e);down=true;Animate();}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);down=false;Animate();}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;float s=Math.Min(g.DpiX/96f,Height/36f);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.Clear(Parent.BackColor);
        Color bg=BackColor,fg=ForeColor;
        if(!Enabled&&!Selected){bg=M.Blend(Parent.BackColor,bg,.34f);fg=M.Blend(Parent.BackColor,M.Text,.48f);}
        else bg=M.Blend(bg,fg,amount*.16f);
        float scale=Segment!=0?1:1-amount*.035f;
        g.TranslateTransform(Width*(1-scale)/2,Height*(1-scale)/2);g.ScaleTransform(scale,scale);
        if(Segment!=0){
            var state=g.Save();
            g.SetClip(ClientRectangle);
            float left=Segment<0?.75f*s:-Height;
            using(var path=M.Round(new RectangleF(left,.75f*s,Width+Height*(Segment==2?2:1)-.75f*s,Height-1.5f*s),Height/2f))
            using(var pen=new Pen(M.Outline,1.1f*s))
            using(var fill=new SolidBrush(bg)){
                g.FillPath(fill,path);g.DrawPath(pen,path);
                if(Segment>0)g.DrawLine(pen,.5f*s,0,.5f*s,Height);
            }
            g.Restore(state);
            if(Selected){
                using(var pen=new Pen(fg,1.8f*s)){
                    float x=(Width-g.MeasureString(Text,Font,PointF.Empty,StringFormat.GenericTypographic).Width-20*s)/2,y=Height/2f;
                    pen.StartCap=pen.EndCap=LineCap.Round;
                    g.DrawLines(pen,new[]{new PointF(x,y),new PointF(x+4*s,y+4*s),new PointF(x+12*s,y-4*s)});
                }
            }
        }else M.Fill(g,bg,0,0,Width,Height,Height/2f);
        var bounds=ClientRectangle;if(Selected)bounds.Offset((int)(10*s),0);
        if(ScanIcon){
            float left=(Width-g.MeasureString(Text,Font,PointF.Empty,StringFormat.GenericTypographic).Width-28*s)/2f;
            float x=Math.Max(7*s,left),y=Height/2f-9*s;
            using(var pen=new Pen(fg,1.8f*s)){
                pen.StartCap=pen.EndCap=LineCap.Round;
                foreach(float dx in new[]{0f,18f})foreach(float dy in new[]{0f,18f}){
                    float ax=x+dx*s,ay=y+dy*s;
                    g.DrawLine(pen,ax,ay,ax+(dx==0?4:-4)*s,ay);
                    g.DrawLine(pen,ax,ay,ax,ay+(dy==0?4:-4)*s);
                }
            }
            using(var brush=new SolidBrush(fg)){
                for(int i=0;i<4;i++)g.FillRectangle(brush,x+(4+i%2*6)*s,y+(4+i/2*6)*s,4*s,4*s);
            }
            bounds.Offset((int)(14*s),0);
        }
        M.Draw(g,Text,Font,bounds,fg,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis);
        if(Focused&&ShowFocusCues)using(var p=new Pen(fg,1.4f*s))using(var path=M.Round(new RectangleF(3,3,Width-6,Height-6),Height/2))g.DrawPath(p,path);
    }
}
class Slider:CheckBox {
    public bool Live;
    readonly Timer motion=new Timer{Interval=15};
    float pos,from;
    int start;
    public Slider(){
        DoubleBuffered=true;Cursor=Cursors.Hand;
        motion.Tick+=(s,e)=>{
            float t=Math.Min(1f,Math.Max(0f,(Environment.TickCount-start)/145f));float z=1-t;
            pos=from+((Checked?1:0)-from)*(1-z*z*z);Invalidate();if(t>=1)motion.Stop();
        };
    }
    protected override void OnCheckedChanged(EventArgs e){
        base.OnCheckedChanged(e);
        if(!IsHandleCreated){pos=Checked?1:0;return;}
        from=pos;start=Environment.TickCount;motion.Start();
    }
    protected override void Dispose(bool disposing){if(disposing)motion.Dispose();base.Dispose(disposing);}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;float s=Math.Min(g.DpiX/96f,Height/36f);g.SmoothingMode=SmoothingMode.AntiAlias;
        g.Clear(Parent.BackColor);
        float x=Width-53*s,y=Height/2f-16*s;
        M.Fill(g,M.Blend(M.Outline,(Live?M.Live:M.Accent),pos),x,y,52*s,32*s,16*s);
        M.Fill(g,M.Blend(Color.FromArgb(230,224,233),(Live?M.Live:M.Accent),pos),x+2*s,y+2*s,48*s,28*s,14*s);
        float radius=(8+4*pos)*s;
        using(var b=new SolidBrush(M.Blend(M.Outline,Color.White,pos)))
            g.FillEllipse(b,x+(16+20*pos)*s-radius,y+16*s-radius,radius*2,radius*2);
        M.Draw(g,Text,Font,ClientRectangle,M.Text,TextFormatFlags.VerticalCenter|TextFormatFlags.Left);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
}

class QualityBar:Control {
    public bool Live;
    readonly Timer motion=new Timer{Interval=15};
    readonly string[] labels={"低","中","高","超高","极致"};
    float pos,from;
    int start,index=-1;
    public Action<int> Changed;
    public QualityBar(){
        DoubleBuffered=true;TabStop=true;Cursor=Cursors.Hand;AccessibleRole=AccessibleRole.Slider;
        motion.Tick+=(s,e)=>{
            float t=Math.Max(0,Math.Min(1,(Environment.TickCount-start)/210f));
            pos=from+(index-from)*(1-(float)Math.Pow(1-t,4));
            Invalidate();if(t>=1)motion.Stop();
        };
    }
    public void SelectLevel(int i){
        if(index==i)return;
        bool init=index<0||!IsHandleCreated;
        index=i;AccessibleName="画质 "+labels[i];
        if(init){pos=i;Invalidate();return;}
        from=pos;start=Environment.TickCount;motion.Start();
    }
    void Pick(int i){i=Math.Max(0,Math.Min(4,i));if(i!=index&&Changed!=null)Changed(i);}
    void Seek(int x){Pick((int)Math.Round((x-Width*.085)/(Width*.83)*4));}
    protected override void OnMouseDown(MouseEventArgs e){
        base.OnMouseDown(e);if(e.Button==MouseButtons.Left){Focus();Capture=true;Seek(e.X);Invalidate();}
    }
    protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);if(Capture&&e.Button==MouseButtons.Left)Seek(e.X);}
    protected override void OnMouseUp(MouseEventArgs e){base.OnMouseUp(e);Capture=false;Invalidate();}
    protected override bool IsInputKey(Keys k){return k==Keys.Left||k==Keys.Right||base.IsInputKey(k);}
    protected override void OnKeyDown(KeyEventArgs e){
        if(e.KeyCode==Keys.Left)Pick(index-1);else if(e.KeyCode==Keys.Right)Pick(index+1);
        else if(e.KeyCode==Keys.Home)Pick(0);else if(e.KeyCode==Keys.End)Pick(4);else base.OnKeyDown(e);
    }
    protected override void Dispose(bool d){if(d)motion.Dispose();base.Dispose(d);}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(BackColor);
        float s=Height/62f,x=Width*.085f,step=Width*.83f/4,y=Height*.69f;
        float thumb=x+pos*step;
        Color accent=Live?M.Live:M.Accent;
        M.Fill(g,Live?Color.FromArgb(188,223,215):Color.FromArgb(208,188,255),x-3*s,y-3*s,step*4+6*s,6*s,3*s);
        if(thumb>x)M.Fill(g,accent,x-3*s,y-3*s,thumb-x+3*s,6*s,3*s);
        for(int i=0;i<5;i++){
            float center=x+step*i;
            if(Math.Abs(center-thumb)>8*s)using(var b=new SolidBrush(i<pos?accent:Live?Color.FromArgb(151,194,185):Color.FromArgb(182,157,219)))
                g.FillEllipse(b,center-5*s,y-5*s,10*s,10*s);
            var area=new Rectangle((int)(center-step/2),0,(int)step,(int)(Height*.36));
            M.Draw(g,labels[i],Font,area,i==index?(Live?M.Live:M.Accent):M.Sub,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter);
        }
        float w=Capture?11:9;
        M.Fill(g,Live?M.LiveBand:M.Hero,thumb-(w+5)*s,y-(w+5)*s,2*(w+5)*s,2*(w+5)*s,(w+5)*s);
        M.Fill(g,accent,thumb-w*s,y-w*s,2*w*s,2*w*s,w*s);
        if(Focused&&ShowFocusCues)ControlPaint.DrawFocusRectangle(g,ClientRectangle);
    }
}

// A bounded, snapping wheel. Pointer coordinates, keyboard and wheel share the same selection.
sealed class OptionWheel:Control {
    readonly string[] items;
    readonly string caption;
    readonly bool loop;
    int Wrap(int n){return (n%items.Length+items.Length)%items.Length;}
    readonly Timer motion=new Timer{Interval=15};
    readonly Action<int> changed;
    float position,origin,downPosition;
    int target,started,downY,accum;
    bool dragging,pressed,hover;
    public bool Live;
    public int Value {get{return target;}}
    internal bool Moving {get{return motion.Enabled;}}
    // The home screen and advanced choices are one-tap segments. The audio
    // calibration dialog retains its fine-grained wheel.
    public bool Segments;
    float CaptionWidth {get{return Width*.176f;}}
    void PaintChoices(Graphics g){
        float s=Width/476f,left=CaptionWidth,span=(Width-left)/items.Length;
        var flags=TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix;
        using(var ink=new Font(Font.FontFamily,15.8f*s,FontStyle.Bold,GraphicsUnit.Pixel))
            M.Draw(g,caption,ink,new Rectangle(4,0,(int)left-4,Height),M.Sub,flags);
        M.Fill(g,Color.FromArgb(254,251,255),left,0,Width-left,Height,Height/2f);
        float spot=Math.Max(0,Math.Min(items.Length-1,position));
        if(Math.Abs(position-target)>items.Length/2f)spot=target;
        M.Fill(g,Live?M.LiveBand:M.Hero,left+span*spot,0,span,Height,Height/2f);
        for(int i=0;i<items.Length;i++){
            var box=new Rectangle((int)(left+span*i),0,(int)span,Height);
            bool selected=i==target;
            using(var ink=new Font(Font.FontFamily,(items.Length>3?14.8f:16)*s,selected?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
                M.Draw(g,items[i],ink,box,selected?(Live?M.Live:M.Deep):M.Sub,flags|TextFormatFlags.HorizontalCenter);
        }
        if(Focused&&ShowFocusCues)using(var pen=new Pen(M.Accent,1.5f*s))
            using(var outline=M.Round(new RectangleF(left+target*span+2,2,span-4,Height-4),Height/2f))g.DrawPath(pen,outline);
    }
    float Pitch {get{return Segments?Width*.061f:Height*.27f;}}
    float Center {get{return Height*.596f;}}
    public OptionWheel(string name,string[] labels,Action<int> onChange,bool cyclic){
        loop=cyclic;
        caption=name;items=labels;changed=onChange;
        AccessibleRole=AccessibleRole.SpinButton;AccessibleName=name;
        TabStop=true;DoubleBuffered=true;Cursor=Cursors.SizeNS;
        motion.Tick+=(s,e)=>{
            float t=Math.Max(0,Math.Min(1,unchecked(Environment.TickCount-started)/(loop?210f:175f)));
            position=origin+(target-origin)*(1-(float)Math.Pow(1-t,4));
            if(t>=1)motion.Stop();Invalidate();
        };
    }
    protected override void Dispose(bool d){if(d)motion.Dispose();base.Dispose(d);}
    public void Sync(int index){
        if(target==index&&Text.Length!=0)return;
        motion.Stop();pressed=false;if(Capture)Capture=false;
        bool animate=Text.Length!=0&&IsHandleCreated&&Visible;
        target=index;Text=items[index];accum=0;
        if(animate){
            if(loop)position+=(float)Math.Round((target-position)/items.Length)*items.Length;
            origin=position;started=Environment.TickCount;motion.Start();
        }else position=index;
        Invalidate();
    }
    void Set(int index){
        int next=loop?Wrap(index):Math.Max(0,Math.Min(items.Length-1,index));
        if(loop)position+=next-index;
        bool notify=next!=target;
        target=next;Text=items[target];
        origin=position;started=Environment.TickCount;
        if(origin!=target)motion.Start();else {motion.Stop();Invalidate();}
        if(notify)changed(target);
    }
    protected override bool IsInputKey(Keys k){return k==Keys.Up||k==Keys.Down||k==Keys.Home||k==Keys.End||Segments&&(k==Keys.Left||k==Keys.Right)||base.IsInputKey(k);}
    protected override void OnKeyDown(KeyEventArgs e){
        if(e.KeyCode==Keys.Up||e.KeyCode==Keys.Left)Set(target-1);else if(e.KeyCode==Keys.Down||e.KeyCode==Keys.Right)Set(target+1);
        else if(e.KeyCode==Keys.Home)Set(0);else if(e.KeyCode==Keys.End)Set(items.Length-1);else {base.OnKeyDown(e);return;}
        e.Handled=true;
    }
    public void ScrollBy(int delta){
        if(pressed||Live)return;
        accum+=delta;int steps=accum/120;accum%=120;
        if(steps!=0)Set(target-steps);
    }
    protected override void OnMouseWheel(MouseEventArgs e){
        ScrollBy(e.Delta);
        var handled=e as HandledMouseEventArgs;if(handled!=null)handled.Handled=true;
    }
    protected override void OnMouseEnter(EventArgs e){base.OnMouseEnter(e);hover=true;Invalidate();}
    protected override void OnMouseLeave(EventArgs e){base.OnMouseLeave(e);hover=false;accum=0;Invalidate();}
    protected override void OnMouseDown(MouseEventArgs e){
        if(e.Button!=MouseButtons.Left)return;
        Focus();Capture=true;motion.Stop();downPosition=position;downY=e.Y;dragging=false;pressed=true;
    }
    protected override void OnMouseMove(MouseEventArgs e){
        if(!pressed||!Capture||e.Button!=MouseButtons.Left)return;
        if(Math.Abs(downY-e.Y)>Pitch*.14)dragging=true;
        if(!dragging)return;
        float raw=downPosition+(downY-e.Y)/Pitch;
        position=loop?raw-.075f*(float)Math.Sin(2*Math.PI*raw):Math.Max(0,Math.Min(items.Length-1,raw));
        Invalidate();
    }
    protected override void OnMouseCaptureChanged(EventArgs e){
        base.OnMouseCaptureChanged(e);
        if(!Capture&&pressed){pressed=false;position=target;Invalidate();}
    }
    protected override void OnMouseUp(MouseEventArgs e){
        if(!pressed||e.Button!=MouseButtons.Left)return;
        pressed=false;Capture=false;
        int delta=downY-e.Y;
        if(dragging||Math.Abs(delta)>Pitch*.2f){
            int n=(int)Math.Round(downPosition+delta/Pitch);
            if(n==target&&Math.Abs(delta)>Pitch*.3f)n+=Math.Sign(delta);
            Set(n);
        }else if(Segments){
            if(e.X>=CaptionWidth&&e.X<Width&&e.Y>=0&&e.Y<Height)Set((int)((e.X-CaptionWidth)*items.Length/(Width-CaptionWidth)));
        }else Set(target+(e.Y<Center-Pitch*.5f?-1:e.Y>Center+Pitch*.5f?1:0));
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.Clear(BackColor);g.SmoothingMode=SmoothingMode.AntiAlias;
        if(Segments){PaintChoices(g);return;}
        float h=Pitch,y=Center,s=Height/100f;
        var flags=TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
        using(var font=new Font(Font.FontFamily,14*s,FontStyle.Bold,GraphicsUnit.Pixel))
            M.Draw(g,caption,font,new Rectangle(0,0,Width,(int)(19*s)),hover?M.Accent:M.Sub,flags);
        bool active=hover||pressed||(Focused&&ShowFocusCues);
        M.Fill(g,Live?M.LiveBand:active?Color.FromArgb(220,205,252):M.Tonal,0,y-h/2,Width,h,0.5f);
        using(var pen=new Pen(Live?Color.FromArgb(119,174,162):active?M.Accent:Color.FromArgb(178,155,217),Math.Max(1,s))){
            g.DrawLine(pen,0,y-h*.5f,Width,y-h*.5f);
            g.DrawLine(pen,0,y+h*.5f,Width,y+h*.5f);
        }
        g.SetClip(new Rectangle(0,(int)(20*s),Width,Height-(int)(20*s)));
        int middle=(int)Math.Round(position);
        for(int i=middle-2;i<=middle+2;i++){
            if(!loop&&(i<0||i>=items.Length))continue;
            float distance=Math.Abs(i-position);if(distance>1.65f)continue;
            float strength=Math.Max(0,1-distance);
            var fg=M.Blend(Live?M.Live:M.Deep,BackColor,Math.Min(1,.46f*distance));
            var box=new Rectangle(0,(int)(y+(i-position-.5f)*h),Width,(int)h);
            using(var font=new Font(Font.FontFamily,(13.6f+strength*4.1f)*s,distance<.5f?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel))
                M.Draw(g,items[Wrap(i)],font,box,fg,flags|TextFormatFlags.PreserveGraphicsClipping);
        }
    }
}
class SurfaceDialog:Form {
    readonly Timer fade=new Timer{Interval=15};
    int fadeStart;
    bool CanAnimate {get{return !Disposing&&!IsDisposed&&IsHandleCreated&&Visible;}}
    public SurfaceDialog(string title,int w,int h){
        App.Init(this,title,w,h);DoubleBuffered=true;FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;BackColor=M.Sheet;
        App.L(this,title,24,15,w-48,40,13,true);
        fade.Tick+=FadeTick;
    }
    protected override void OnShown(EventArgs e){
        if(!CanAnimate)return;
        using(var path=M.Round(ClientRectangle,Width*.078f))Region=new Region(path);
        Opacity=.60;fadeStart=Environment.TickCount;fade.Start();
        base.OnShown(e);
    }
    void FadeTick(object sender,EventArgs e){
        if(!CanAnimate||!fade.Enabled)return;
        double t=Math.Min(1,Math.Max(0,unchecked(Environment.TickCount-fadeStart)/155.0));
        if(t>=1)fade.Stop();
        Opacity=1-.4*Math.Pow(1-t,3);
    }
    // ShowDialog may hide the window, and direct Dispose can skip FormClosed entirely.
    protected override void OnVisibleChanged(EventArgs e){
        if(!Visible)fade.Stop();
        base.OnVisibleChanged(e);
    }
    protected override void OnHandleDestroyed(EventArgs e){
        fade.Stop();
        base.OnHandleDestroyed(e);
    }
    protected override void Dispose(bool disposing){
        if(disposing){fade.Tick-=FadeTick;fade.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnPaint(PaintEventArgs e){
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        using(var line=new Pen(M.Line,2))using(var shape=M.Round(new RectangleF(1,1,Width-2,Height-2),Width*.078f))
            e.Graphics.DrawPath(line,shape);
    }
    protected void Actions(int y,bool cancel){
        if(cancel)CancelButton=App.B(this,"取消",128,y,78,40,()=>DialogResult=DialogResult.Cancel);
        AcceptButton=App.B(this,"确定",212,y,92,40,()=>DialogResult=DialogResult.OK,true);
    }
    public static bool Ask(Form owner,string title,string body,bool cancel=false){
        using(var d=new SurfaceDialog(title,328,226)){
            App.L(d,body,24,54,280,100).ForeColor=M.Sub;d.Actions(165,cancel);
            if(cancel)d.AcceptButton=d.CancelButton;
            if(owner==null){d.StartPosition=FormStartPosition.CenterScreen;d.ShowDialog();}else d.ShowDialog(owner);
            return d.DialogResult==DialogResult.OK;
        }
    }
}
