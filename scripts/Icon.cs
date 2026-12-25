using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
class IconBuild {
    static void Main(){
        int[] sizes={16,20,24,32,40,48,64,96,128,256};
        using(var f=new BinaryWriter(File.Create(@"windows\Cast.ico"))){
            f.Write((short)0);f.Write((short)1);f.Write((short)sizes.Length);
            int offset=6+16*sizes.Length;
            using(var body=new MemoryStream()){
                foreach(int size in sizes){
                    using(var bmp=new Bitmap(size,size))
                    using(var g=Graphics.FromImage(bmp))
                    using(var png=new MemoryStream()){
                        g.SmoothingMode=SmoothingMode.AntiAlias;
                        M.Fill(g,M.Accent,0,0,size,size,size*.27f);
                        M.Logo(g,size*.115f,size*.115f,size*.77f,Color.White);
                        bmp.Save(png,ImageFormat.Png);
                        f.Write((byte)size);f.Write((byte)size);f.Write((short)0);
                        f.Write((short)1);f.Write((short)32);
                        f.Write((int)png.Length);f.Write(offset+(int)body.Length);
                        png.WriteTo(body);
                    }
                }
                body.WriteTo(f.BaseStream);
            }
        }
    }
}
