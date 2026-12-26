package test.mashiro.drop;

import android.app.Activity;
import android.content.ClipData;
import android.content.ClipDescription;
import android.content.ClipboardManager;
import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.os.ParcelFileDescriptor;
import android.os.PersistableBundle;
import android.view.KeyEvent;
import java.io.File;
import java.io.FileOutputStream;
import java.io.FileNotFoundException;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.net.Uri;
import android.os.Bundle;
import android.text.Editable;
import android.text.InputType;
import android.text.TextWatcher;
import android.util.Log;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;
import android.widget.TextView;
import java.io.InputStream;

// Standalone receiving fixture for a disposable emulator, never included in the app.
public final class DropEditor extends Activity {
    static final Uri SAMPLE=Uri.parse("content://test.mashiro.drop.images/test.png");
    // No public storage or network access. Only the URI in a fresh image
    // copy is grantable. Android mediates read access for the receiver.
    public static final class SampleProvider extends ContentProvider {
        public boolean onCreate(){return true;}
        public String getType(Uri uri){return SAMPLE.equals(uri)?"image/png":null;}
        public ParcelFileDescriptor openFile(Uri uri,String mode)throws FileNotFoundException{
            if(!SAMPLE.equals(uri) || !"r".equals(mode))throw new FileNotFoundException();
            return ParcelFileDescriptor.open(new File(getContext().getCacheDir(),"test.png"),ParcelFileDescriptor.MODE_READ_ONLY);
        }
        public Cursor query(Uri u,String[] p,String s,String[] a,String o){return null;}
        public Uri insert(Uri u,ContentValues v){throw new UnsupportedOperationException();}
        public int delete(Uri u,String s,String[] a){return 0;}
        public int update(Uri u,ContentValues v,String s,String[] a){return 0;}
    }
    private void picture(final boolean sensitive,final boolean shortcut){
        Bitmap b=Bitmap.createBitmap(213,137,Bitmap.Config.ARGB_8888);
        java.util.Random r=new java.util.Random(301);
        for(int y=0;y<b.getHeight();y++)for(int x=0;x<b.getWidth();x++)
            b.setPixel(x,y,0xff000000|r.nextInt(0x1000000));
        b.setPixel(0,0,0xff0eb85b);
        try(FileOutputStream out=new FileOutputStream(new File(getCacheDir(),"test.png"))){
            b.compress(Bitmap.CompressFormat.PNG,100,out);
        }catch(Exception error){throw new IllegalStateException(error);}
        android.widget.ImageView v=new android.widget.ImageView(this);
        v.setImageBitmap(b);
        v.setFocusableInTouchMode(true);
        v.setOnKeyListener((view,key,e)->{
            if(shortcut ? key!=KeyEvent.KEYCODE_C || !e.isCtrlPressed() : key!=KeyEvent.KEYCODE_COPY)return false;
            if(e.getAction()==KeyEvent.ACTION_DOWN){
                ClipData c=ClipData.newUri(getContentResolver(),"test",SAMPLE);
                if(sensitive){
                    PersistableBundle flags=new PersistableBundle();
                    flags.putBoolean(ClipDescription.EXTRA_IS_SENSITIVE,true);
                    c.getDescription().setExtras(flags);
                }
                getSystemService(ClipboardManager.class).setPrimaryClip(c);
                Log.i("DropCheck","image copy requested");
            }
            return true;
        });
        setContentView(v);
        v.requestFocus();
    }
    public void onCreate(Bundle saved){
        super.onCreate(saved);
        String mode=getIntent().getStringExtra("mode");
        if("photo".equals(mode)||"private-photo".equals(mode)||"shortcut".equals(mode)){
            picture("private-photo".equals(mode),"shortcut".equals(mode));
            return;
        }
        if("none".equals(mode)){
            TextView label=new TextView(this);
            label.setText("No active editor");
            setContentView(label);
            return;
        }
        final boolean keys="keys".equals(mode);
        EditText input=new EditText(this);
        input.setId("rich".equals(mode)?101:102);
        input.setMinLines(4);
        input.setInputType(InputType.TYPE_CLASS_TEXT|("secret".equals(mode)?
            InputType.TYPE_TEXT_VARIATION_PASSWORD:InputType.TYPE_TEXT_FLAG_MULTI_LINE));
        if(keys||"rich".equals(mode))input.setOnReceiveContentListener(new String[]{"image/*"},(v,payload)->{
            ClipData clip=payload.getClip();
            Uri uri=clip.getItemAt(0).getUri();
            if(uri==null)return payload;
            try(InputStream stream=getContentResolver().openInputStream(uri)){
                Bitmap image=BitmapFactory.decodeStream(stream);
                Log.i("DropCheck","image="+image.getWidth()+"x"+image.getHeight()+" pixel="+Integer.toHexString(image.getPixel(0,0)));
                image.recycle();
            }catch(Exception e){Log.e("DropCheck","image failed "+e.getClass().getSimpleName());}
            return null;
        });
        final boolean copy="copy".equals(mode);
        String sample=copy?"选中🌏\n\nab":"xy";
        boolean blank="blank".equals(mode);
        input.setText(blank?"":"AB"+sample+"CD");
        if(copy)input.setOnKeyListener((v,k,e)->{
            if(k==KeyEvent.KEYCODE_COPY)Log.i("DropCheck","using copy key");
            return false;
        });
        input.addTextChangedListener(new TextWatcher(){
            public void beforeTextChanged(CharSequence c,int s,int l,int a){}
            public void onTextChanged(CharSequence c,int s,int old,int n){}
            public void afterTextChanged(Editable text){
                boolean exact=text.toString().equals("AB你好 🌏\nline 2\n\nabc & ' <>CD");
                Log.i("DropCheck","text length="+text.length()+" exact="+exact);
                if(keys){
                    String[] expected={"AB你好🌏CD","AB你好CD","AB你好xCD","AB你好x中CD","AB你好x中文CD",
                            "AB你好x中D","AB你好xD","AB你好🌏CD","AB测试完成CD","AB测试完CD",
                            "ABxCD","ABx中CD","ABx中文CD","ABx中D","ABxD","AB中文CD","AB中CD",
                            "ABCD","AB你CD","AB测试CD","AB测试完毕CD"};
                    int match=java.util.Arrays.asList(expected).indexOf(text.toString());
                    Log.i("DropCheck","key-step="+match);
                }
            }
        });
        setContentView(input);
        input.requestFocus();
        if(blank)input.setSelection(0);
        else input.setSelection(2,"empty".equals(mode)?2:2+sample.length());
        input.postDelayed(()->getSystemService(InputMethodManager.class).showSoftInput(input,0),220);
    }
}
