package com.genymobile.scrcpy.wrappers;

import android.content.ContentResolver;
import android.content.Context;
import android.content.IContentProvider;
import android.net.Uri;
import android.os.Binder;
import com.genymobile.scrcpy.FakeContext;

// FakeContext's resolver does not implement unstable provider acquisition,
// required by openInputStream(). Scope both Android resolver references to
// one authority and release the external provider even after cancellation.
public final class SelectionImage extends ContentResolver implements AutoCloseable {
    private final String authority;
    private final Binder token=new Binder();
    private IContentProvider provider;
    public SelectionImage(Uri image){
        super(FakeContext.get());
        authority=image.getAuthority();
        if(!"content".equals(image.getScheme()) || authority==null || authority.isEmpty()
                || authority.contains("@"))throw new IllegalArgumentException();
        provider=ServiceManager.getActivityManager().getContentProviderExternal(authority,token);
        if(provider==null)throw new IllegalStateException();
    }
    protected IContentProvider acquireProvider(Context c,String name){
        return authority.equals(name)?provider:null;
    }
    protected IContentProvider acquireUnstableProvider(Context c,String name){
        return acquireProvider(c,name);
    }
    public boolean releaseProvider(IContentProvider value){return value==provider;}
    public boolean releaseUnstableProvider(IContentProvider value){return value==provider;}
    public void unstableProviderDied(IContentProvider value){close();}
    public void close(){
        if(provider!=null){
            provider=null;
            ServiceManager.getActivityManager().removeContentProviderExternal(authority,token);
        }
    }
}
