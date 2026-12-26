using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;
using ComData=System.Runtime.InteropServices.ComTypes.IDataObject;
using Stat=System.Runtime.InteropServices.ComTypes.STATSTG;

// Shell virtual files: a drag advertises names/sizes only. Explorer asks for
// one IStream per dropped item. No %TEMP% copies, placeholders or deletes.
[ComVisible(true),ClassInterface(ClassInterfaceType.None)]
public sealed class PhoneDrag : ComData, IDisposable {
    static readonly short Descriptors=(short)DataFormats.GetFormat("FileGroupDescriptorW").Id;
    static readonly short Contents=(short)DataFormats.GetFormat("FileContents").Id;
    const int FormatError=unchecked((int)0x80040064),Unsupported=unchecked((int)0x80040003);
    readonly PhoneFiles files;
    readonly PhoneEntry[] items;
    readonly string[] names;
    readonly List<PhoneStream> streams=new List<PhoneStream>();
    bool closed;
    internal bool Failed;
    internal PhoneDrag(PhoneFiles files,PhoneEntry[] items){
        this.files=files;
        this.items=items;
        names=new string[items.Length];
        var taken=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<items.Length;i++){
            string name=PhoneFiles.SafeName(items[i].Name);
            names[i]=name;
            for(int j=1;!taken.Add(names[i]);j++)
                names[i]=System.IO.Path.GetFileNameWithoutExtension(name)+" ("+j+")"+System.IO.Path.GetExtension(name);
            if(items[i].Folder||names[i].Length>=260)throw new ArgumentException();
        }
    }
    [DllImport("shell32.dll",PreserveSig=false)]
    static extern void SHCreateStdEnumFmtEtc(int count,[In] FORMATETC[] formats,out IEnumFORMATETC result);
    [DllImport("kernel32.dll")]static extern IntPtr GlobalAlloc(uint flags,UIntPtr bytes);
    [DllImport("kernel32.dll")]static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")]static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")]static extern IntPtr GlobalFree(IntPtr handle);
    static FORMATETC Format(short id,TYMED kind,int index){
        return new FORMATETC{cfFormat=id,dwAspect=DVASPECT.DVASPECT_CONTENT,tymed=kind,lindex=index};
    }
    public IEnumFORMATETC EnumFormatEtc(DATADIR direction){
        if(direction!=DATADIR.DATADIR_GET)throw new NotImplementedException();
        IEnumFORMATETC result;
        SHCreateStdEnumFmtEtc(2,new[]{Format(Descriptors,TYMED.TYMED_HGLOBAL,-1),Format(Contents,TYMED.TYMED_ISTREAM,0)},out result);
        return result;
    }
    public int QueryGetData(ref FORMATETC format){
        if(!closed && format.dwAspect==DVASPECT.DVASPECT_CONTENT){
            if(format.cfFormat==Descriptors&&(format.tymed&TYMED.TYMED_HGLOBAL)!=0)return 0;
            if(format.cfFormat==Contents&&(format.tymed&TYMED.TYMED_ISTREAM)!=0&&
                    format.lindex>=-1&&format.lindex<items.Length)return 0;
        }
        return FormatError;
    }
    IntPtr Metadata(){
        // FILEGROUPDESCRIPTORW starts with cItems. FILEDESCRIPTORW has a
        // 72-byte fixed part followed by WCHAR cFileName[MAX_PATH].
        const int stride=72+260*2;
        IntPtr block=GlobalAlloc(0x42,(UIntPtr)checked((uint)(4+stride*items.Length)));
        if(block==IntPtr.Zero)throw new OutOfMemoryException();
        IntPtr data=GlobalLock(block);
        if(data==IntPtr.Zero){GlobalFree(block);throw new OutOfMemoryException();}
        try{
            Marshal.WriteInt32(data,items.Length);
            for(int i=0;i<items.Length;i++){
                var entry=items[i];
                int pos=4+stride*i;
                int flags=0x4|0x40|0x4000; // FD_ATTRIBUTES | FD_FILESIZE | FD_PROGRESSUI
                if(entry.Modified>0&&entry.Modified<253402300800000L){
                    flags|=0x20;
                    Marshal.WriteInt64(data,pos+56,(entry.Modified+11644473600000L)*10000);
                }
                Marshal.WriteInt32(data,pos,flags);
                Marshal.WriteInt32(data,pos+36,0x80);
                Marshal.WriteInt32(data,pos+64,(int)(entry.Size>>32));
                Marshal.WriteInt32(data,pos+68,(int)entry.Size);
                byte[] bytes=Encoding.Unicode.GetBytes(names[i]);
                Marshal.Copy(bytes,0,IntPtr.Add(data,pos+72),bytes.Length);
            }
        }finally{GlobalUnlock(block);}
        return block;
    }
    public void GetData(ref FORMATETC format,out STGMEDIUM medium){
        if(QueryGetData(ref format)!=0)throw new COMException("Unsupported clipboard format",FormatError);
        medium=new STGMEDIUM();
        if(format.cfFormat==Descriptors){
            medium.tymed=TYMED.TYMED_HGLOBAL;
            medium.unionmember=Metadata();
        }else{
            int index=Math.Max(0,format.lindex);
            var stream=new PhoneStream(this,items[index],names[index]);
            streams.Add(stream);
            medium.tymed=TYMED.TYMED_ISTREAM;
            medium.unionmember=Marshal.GetComInterfaceForObject(stream,typeof(IStream));
        }
    }
    public void GetDataHere(ref FORMATETC format,ref STGMEDIUM medium){throw new NotImplementedException();}
    public void SetData(ref FORMATETC format,ref STGMEDIUM medium,bool release){throw new NotImplementedException();}
    public int GetCanonicalFormatEtc(ref FORMATETC input,out FORMATETC output){output=input;output.ptd=IntPtr.Zero;return 0x40130;}
    public int DAdvise(ref FORMATETC format,ADVF flags,IAdviseSink sink,out int connection){connection=0;return Unsupported;}
    public void DUnadvise(int connection){throw new COMException("",Unsupported);}
    public int EnumDAdvise(out IEnumSTATDATA data){data=null;return Unsupported;}
    public void Dispose(){
        closed=true;
        foreach(var stream in streams)stream.Dispose();
        streams.Clear();
    }

    [ComVisible(true),ClassInterface(ClassInterfaceType.None)]
    public sealed class PhoneStream : IStream, IDisposable {
        readonly PhoneDrag owner;
        readonly PhoneEntry entry;
        readonly string name;
        PhoneFiles.Download remote;
        long position;
        internal PhoneStream(PhoneDrag owner,PhoneEntry entry,string name){
            this.owner=owner;this.entry=entry;this.name=name;
        }
        public void Dispose(){if(remote!=null){remote.Dispose();remote=null;}}
        public void Read(byte[] buffer,int count,IntPtr read){
            int n=0;
            try{
                if(owner.closed||owner.files.Closed)throw new System.IO.IOException();
                if(position<entry.Size&&count>0){
                    if(remote==null)remote=new PhoneFiles.Download(owner.files,entry);
                    n=remote.Read(buffer,0,count);
                    position+=n;
                }
            }catch(Exception){
                owner.Failed=true;
                Dispose();
                throw new COMException("手机文件读取失败",unchecked((int)0x8003001E));
            }
            if(read!=IntPtr.Zero)Marshal.WriteInt32(read,n);
        }
        public void Stat(out Stat stat,int flags){
            stat=new Stat{type=2,cbSize=entry.Size,pwcsName=(flags&1)==0?name:null};
        }
        public void Seek(long delta,int from,IntPtr result){
            long pos=from==0?delta:from==1?position+delta:from==2?entry.Size+delta:-1;
            if(pos<0||pos>entry.Size||pos!=position&&pos!=0&&pos!=entry.Size)
                throw new COMException("Sequential stream",unchecked((int)0x80030001));
            if(pos!=position){Dispose();position=pos;}
            if(result!=IntPtr.Zero)Marshal.WriteInt64(result,position);
        }
        public void CopyTo(IStream destination,long count,IntPtr read,IntPtr written){
            byte[] data=new byte[65536];
            long total=0;
            IntPtr result=Marshal.AllocCoTaskMem(4);
            try{
                while(total<count&&position<entry.Size){
                    Read(data,(int)Math.Min(count-total,data.Length),result);
                    int n=Marshal.ReadInt32(result);
                    if(n<1)throw new System.IO.EndOfStreamException();
                    destination.Write(data,n,result);
                    if(Marshal.ReadInt32(result)!=n)throw new System.IO.IOException();
                    total+=n;
                }
            }finally{Marshal.FreeCoTaskMem(result);}
            if(read!=IntPtr.Zero)Marshal.WriteInt64(read,total);
            if(written!=IntPtr.Zero)Marshal.WriteInt64(written,total);
        }
        public void Commit(int flags){}
        public void Write(byte[] data,int n,IntPtr written){throw new NotSupportedException();}
        public void SetSize(long size){throw new NotSupportedException();}
        public void LockRegion(long pos,long size,int kind){throw new NotSupportedException();}
        public void UnlockRegion(long pos,long size,int kind){throw new NotSupportedException();}
        public void Revert(){throw new NotSupportedException();}
        public void Clone(out IStream copy){throw new NotSupportedException();}
    }
}
