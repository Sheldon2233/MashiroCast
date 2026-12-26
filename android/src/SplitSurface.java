package cn.mashiro.cast;

import android.graphics.SurfaceTexture;
import com.genymobile.scrcpy.video.FrameCadence;
import android.opengl.*;
import android.os.*;
import android.view.Surface;
import java.nio.*;
import java.util.concurrent.*;
import static android.opengl.EGL14.*;
import static android.opengl.GLES20.*;

/** One capture, a paced software encoder or two/four GPU crops. All encoder surfaces receive the very same frame timestamp. */
final class SplitSurface implements AutoCloseable {
    private final HandlerThread worker=new HandlerThread("CastCrop",android.os.Process.THREAD_PRIORITY_MORE_FAVORABLE);
    private final Handler handler;
    private EGLSurface[] outputs;
    private EGLDisplay egl=EGL_NO_DISPLAY;
    private EGLContext ctx=EGL_NO_CONTEXT;
    private int program,tile,transform;
    private final float[] matrix=new float[16];
    private FloatBuffer vertices;
    private SurfaceTexture texture;
    private Surface input;
    private volatile boolean closed;
    // Single software encoders can otherwise accumulate hundreds of milliseconds
    // of stale input. Coalesce unencoded images on the EGL thread, never packets.
    private boolean encoding,pending,scheduled;
    private long pendingNs,nextNs,period;
    private volatile long submittedNs;
    boolean stalled(){
        long sent=submittedNs;
        return sent!=0&&System.nanoTime()-sent>1500000000L;
    }
    private void runPump(){
        scheduled=false;
        if(closed||error!=null||!pending||encoding)return;
        long now=System.nanoTime();
        if(now<nextNs){
            scheduled=true;handler.postDelayed(this::runPump,(nextNs-now+999999)/1000000);return;
        }
        try{
            current(0);texture.getTransformMatrix(matrix);
            glUniformMatrix4fv(transform,1,false,matrix,0);
            glUniform4f(tile,1,1,0,0);
            glDrawArrays(GL_TRIANGLE_STRIP,0,4);
            check(EGLExt.eglPresentationTimeANDROID(egl,outputs[0],pendingNs));
            check(eglSwapBuffers(egl,outputs[0]));
            encoding=true;submittedNs=now;pending=false;
            // Keep a stable phase across handler wake-ups, without a
            // catch-up burst when the encoder has missed a deadline.
            nextNs=nextNs==0||now-nextNs>period/2?now+period:nextNs+period;
        }catch(RuntimeException bad){error=bad;}
    }
    private final Runnable release=()->{submittedNs=0;encoding=false;if(!scheduled)runPump();};
    void encoded(){handler.post(release);}

    volatile RuntimeException error;
    private static void check(boolean ok){
        if(!ok)throw new IllegalStateException("GPU crop failed "+eglGetError());
    }
    SplitSurface(){
        worker.start();handler=new Handler(worker.getLooper());
    }
    Surface open(int width,int height,int fps,Surface[] sinks){
        CountDownLatch ready=new CountDownLatch(1);
        handler.post(()->{
            try{init(width,height,fps,sinks);}
            catch(RuntimeException e){error=e;}
            finally{ready.countDown();}
        });
        try{check(ready.await(3,TimeUnit.SECONDS));}
        catch(InterruptedException e){throw new IllegalStateException(e);}
        if(error!=null)throw error;
        return input;
    }
    private int shader(int type,String code){
        int s=glCreateShader(type);
        glShaderSource(s,code);glCompileShader(s);
        int[] result=new int[1];glGetShaderiv(s,GL_COMPILE_STATUS,result,0);
        if(result[0]==0)throw new IllegalStateException(glGetShaderInfoLog(s));
        return s;
    }
    private void init(int w,int h,int fps,Surface[] sinks){
        egl=eglGetDisplay(EGL_DEFAULT_DISPLAY);
        check(eglInitialize(egl,null,0,null,0));
        int[] attr={EGL_RED_SIZE,8,EGL_GREEN_SIZE,8,EGL_BLUE_SIZE,8,EGL_RENDERABLE_TYPE,EGL_OPENGL_ES2_BIT,
                    EGL_SURFACE_TYPE,EGL_WINDOW_BIT,0x3142,1,EGL_NONE};
        EGLConfig[] cfg=new EGLConfig[1];int[] count=new int[1];
        check(eglChooseConfig(egl,attr,0,cfg,0,1,count,0)&&count[0]>0);
        ctx=eglCreateContext(egl,cfg[0],EGL_NO_CONTEXT,new int[]{EGL_CONTEXT_CLIENT_VERSION,2,EGL_NONE},0);
        check(ctx!=EGL_NO_CONTEXT);
        outputs=new EGLSurface[sinks.length];
        for(int i=0;i<sinks.length;i++){
            outputs[i]=eglCreateWindowSurface(egl,cfg[0],sinks[i],new int[]{EGL_NONE},0);
            check(outputs[i]!=EGL_NO_SURFACE);
        }
        current(0);
        int vs=shader(GL_VERTEX_SHADER,"attribute vec2 pos; uniform mat4 st; uniform vec4 crop; varying highp vec2 uv;"+
            "void main(){gl_Position=vec4(pos,0.,1.);uv=(st*vec4((pos*.5+.5)*crop.xy+crop.zw,0.,1.)).xy;}");
        int fs=shader(GL_FRAGMENT_SHADER,"#extension GL_OES_EGL_image_external : require\nprecision highp float;"+
            "varying highp vec2 uv; uniform samplerExternalOES src; void main(){gl_FragColor=texture2D(src,uv);}");
        program=glCreateProgram();glAttachShader(program,vs);glAttachShader(program,fs);
        glBindAttribLocation(program,0,"pos");glLinkProgram(program);
        glGetProgramiv(program,GL_LINK_STATUS,count,0);check(count[0]!=0);
        glDeleteShader(vs);glDeleteShader(fs);
        glUseProgram(program);tile=glGetUniformLocation(program,"crop");transform=glGetUniformLocation(program,"st");
        vertices=ByteBuffer.allocateDirect(32).order(ByteOrder.nativeOrder()).asFloatBuffer();
        vertices.put(new float[]{-1,-1,1,-1,-1,1,1,1}).rewind();
        glVertexAttribPointer(0,2,GL_FLOAT,false,0,vertices);glEnableVertexAttribArray(0);
        int target=GLES11Ext.GL_TEXTURE_EXTERNAL_OES;
        glGenTextures(1,count,0);glBindTexture(target,count[0]);
        glTexParameteri(target,GL_TEXTURE_MIN_FILTER,GL_NEAREST);
        glTexParameteri(target,GL_TEXTURE_MAG_FILTER,GL_NEAREST);
        glTexParameteri(target,GL_TEXTURE_WRAP_S,GL_CLAMP_TO_EDGE);
        glTexParameteri(target,GL_TEXTURE_WRAP_T,GL_CLAMP_TO_EDGE);
        texture=new SurfaceTexture(count[0]);texture.setDefaultBufferSize(w,h);
        input=new Surface(texture);
        if(sinks.length==1){
            glViewport(0,0,w,h);check(glGetError()==GL_NO_ERROR);
            period=1000000000L/fps;
            texture.setOnFrameAvailableListener(t->{
                if(closed||error!=null)return;
                try{
                    t.updateTexImage();pendingNs=t.getTimestamp();
                    if(pendingNs<=0)pendingNs=System.nanoTime();
                    pending=true;if(!scheduled)runPump();
                }catch(RuntimeException bad){error=bad;}
            },handler);
            return;
        }
        boolean vertical=h>=w,quad=sinks.length==4;
        glViewport(0,0,vertical&&!quad?w:w/2,vertical||quad?h/2:h);
        check(glGetError()==GL_NO_ERROR);
        final FrameCadence cadence=new FrameCadence(fps);
        texture.setOnFrameAvailableListener(t->{
            if(closed||error!=null)return;
            try{
                t.updateTexImage();
                long pts=t.getTimestamp();
                if(pts<=0)pts=System.nanoTime();
                if(!cadence.accept(pts))return;
                t.getTransformMatrix(matrix);
                glUniformMatrix4fv(transform,1,false,matrix,0);
                for(int i=0;i<sinks.length;i++){
                    current(i);
                    if(quad)glUniform4f(tile,.5f,.5f,(i%2)*.5f,(1-i/2)*.5f);
                    else if(vertical)glUniform4f(tile,1,.5f,0,(1-i)*.5f);
                    else glUniform4f(tile,.5f,1,i*.5f,0);
                    glDrawArrays(GL_TRIANGLE_STRIP,0,4);
                    check(EGLExt.eglPresentationTimeANDROID(egl,outputs[i],pts));
                    check(eglSwapBuffers(egl,outputs[i]));
                }
            }catch(RuntimeException bad){error=bad;}
        },handler);
    }
    private void current(int i){check(eglMakeCurrent(egl,outputs[i],outputs[i],ctx));}
    @Override public void close(){
        closed=true;
        handler.post(()->{
            if(input!=null)input.release();
            if(texture!=null)texture.release();
            if(egl!=EGL_NO_DISPLAY){
                eglMakeCurrent(egl,EGL_NO_SURFACE,EGL_NO_SURFACE,EGL_NO_CONTEXT);
                if(outputs!=null)for(EGLSurface s:outputs)if(s!=null&&s!=EGL_NO_SURFACE)eglDestroySurface(egl,s);
                if(ctx!=EGL_NO_CONTEXT)eglDestroyContext(egl,ctx);
                eglReleaseThread();eglTerminate(egl);
            }
            worker.quit();
        });
        try{worker.join(500);}catch(InterruptedException e){Thread.currentThread().interrupt();}
    }
}
