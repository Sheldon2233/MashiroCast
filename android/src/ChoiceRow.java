package cn.mashiro.cast;

import android.graphics.Typeface;
import android.util.TypedValue;
import android.view.Gravity;
import android.widget.*;
import java.util.function.IntConsumer;

/** A small, mutually-exclusive selection. A programmatic sync never edits the draft. */
final class ChoiceRow extends LinearLayout {
    private final Main host;
    private final TextView label;
    private final Button[] options;
    private final LinearLayout group;
    private boolean live;
    private int index=-1;
    ChoiceRow(Main host,String title,String[] choices,IntConsumer change){
        super(host);this.host=host;
        setOrientation(HORIZONTAL);setGravity(Gravity.CENTER_VERTICAL);
        label=host.text(this,title,15,Main.INK,true);
        String unit=title.equals("带宽")?"Mbps":title.equals("帧率")?"FPS":"";
        label.setMaxLines(unit.isEmpty()?1:2);
        label.setIncludeFontPadding(false);
        if(!unit.isEmpty()){
            android.text.SpannableString caption=new android.text.SpannableString(title+"\n"+unit);
            caption.setSpan(new android.text.style.RelativeSizeSpan(.75f),title.length()+1,caption.length(),0);
            label.setText(caption);
        }
        label.setAutoSizeTextTypeUniformWithConfiguration(11,16,1,TypedValue.COMPLEX_UNIT_SP);
        label.setLayoutParams(new LayoutParams(host.dp(72),-2));
        group=host.block(null,true);group.setBackground(host.box(0xfffefbff,32));
        addView(group,new LayoutParams(0,-1,1));
        options=new Button[choices.length];
        for(int i=0;i<choices.length;i++){
            final int n=i;
            Button b=options[i]=host.button(group,choices[i],false,()->{
                if(live||n==index)return;
                change.accept(n);
            });
            b.setMaxLines(1);b.setMinHeight(0);b.setMinimumHeight(0);
            b.setPadding(host.dp(2),0,host.dp(2),0);
            b.setAutoSizeTextTypeUniformWithConfiguration(11,15,1,TypedValue.COMPLEX_UNIT_SP);
            b.setLayoutParams(new LayoutParams(0,-1,1));
            b.setContentDescription(title+" "+choices[i]+(unit.isEmpty()?"":" "+unit));
        }
    }
    void fit(int width,int height,int labelWidth){
        int fit=Math.max(40,Math.min(labelWidth,width-options.length*48));
        label.getLayoutParams().width=host.dp(fit);
        for(Button option:options)
            option.setAutoSizeTextTypeUniformWithConfiguration(10,height>=54?17:15,1,TypedValue.COMPLEX_UNIT_SP);
        setLayoutParams(new LayoutParams(-1,host.dp(height)));
    }
    void setLive(boolean value){
        if(live==value)return;
        live=value;
        for(Button b:options)b.setEnabled(!live);
        paintSelection();
    }
    void sync(int n){
        if(index==n)return;
        index=n;paintSelection();
        if(isShown()&&isLaidOut()&&n>=0){
            Button b=options[n];
            b.setAlpha(.65f);
            b.animate().alpha(1).setDuration(175).setInterpolator(Main.EASE).start();
        }
    }
    private void paintSelection(){
        for(int i=0;i<options.length;i++){
            Button b=options[i];boolean active=i==index;
            b.setSelected(active);b.setStateDescription(active?"已选择":"未选择");
            b.setBackground(host.ripple(active?(live?0xffcfebe4:0xffe4d6fc):0x00000000,32));
            b.setTextColor(active?(live?Main.LIVE:0xff392165):Main.INK);
            b.setTypeface(host.getResources().getFont(R.font.rounded),active?Typeface.BOLD:Typeface.NORMAL);
        }
    }
}
