package cn.mashiro.cast;
import android.app.PendingIntent;
import android.content.Intent;
import android.service.quicksettings.*;
public class CastTile extends TileService {
    public void onStartListening(){
        Tile t=getQsTile();
        if(t!=null){t.setState(Tile.STATE_INACTIVE);t.setSubtitle("连接 / 停止");t.updateTile();}
    }
    public void onClick(){
        if(isLocked()){unlockAndRun(this::open);return;}
        open();
    }
    private void open(){
        Intent i=new Intent(this,Quick.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK|Intent.FLAG_ACTIVITY_CLEAR_TOP);
        if(android.os.Build.VERSION.SDK_INT>=34)
            startActivityAndCollapse(PendingIntent.getActivity(this,0,i,PendingIntent.FLAG_IMMUTABLE|PendingIntent.FLAG_UPDATE_CURRENT));
        else startActivityAndCollapse(i);
    }
}
