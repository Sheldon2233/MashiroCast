package cn.mashiro.cast;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.net.Uri;
import android.os.Binder;
import android.os.Bundle;
import android.os.Process;
import com.genymobile.scrcpy.video.ScreenProbe;

// Local, read-only fallback when an OEM rejects a query from scrcpy's shell
// context. No screen content, user identifier, settings or control operations.
public final class ScreenStateProvider extends ContentProvider {
    @Override public boolean onCreate(){return true;}

    @Override public Bundle call(String method,String arg,Bundle extras){
        // ContentProvider.call requires an explicit check, even with a manifest permission.
        int uid=Binder.getCallingUid();
        if(uid!=Process.SHELL_UID && uid!=Process.ROOT_UID)throw new SecurityException();
        if(!ScreenProbe.METHOD.equals(method)||arg!=null)return null;
        long token=Binder.clearCallingIdentity();
        try{
            String state=ScreenProbe.read(getContext());
            Bundle result=new Bundle();
            result.putString("state",ScreenProbe.OPEN.equals(state)||ScreenProbe.LOCKED.equals(state)
                ?state:ScreenProbe.UNKNOWN);
            return result;
        }finally{Binder.restoreCallingIdentity(token);}
    }
    @Override public String getType(Uri uri){return null;}
    @Override public Cursor query(Uri u,String[] p,String s,String[] a,String order){return null;}
    @Override public Uri insert(Uri u,ContentValues v){throw new UnsupportedOperationException();}
    @Override public int update(Uri u,ContentValues v,String s,String[] a){throw new UnsupportedOperationException();}
    @Override public int delete(Uri u,String s,String[] a){throw new UnsupportedOperationException();}
}
