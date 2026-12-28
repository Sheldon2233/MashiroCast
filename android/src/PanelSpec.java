package cn.mashiro.cast;

/** All measurements are in dp inside the current window's safe area. */
final class PanelSpec {
    final int width,height,edge,vertical,gap,gutter,inner,side,minWidth,maxWidth;
    final int slider,button,action,brand,body,section,track,content,pane,heading;
    final boolean split,shortRow,generous,illustrated,tight;
    final int description,caption;
    private static int clamp(float value,int min,int max){
        return Math.max(min,Math.min(max,Math.round(value)));
    }
    PanelSpec(int width,int height){
        this.width=width;this.height=height;
        split=width>=560&&(height<580||width>=840&&width>=height||width>=height*1.20f);
        shortRow=split&&height<540;
        generous=width>=600&&height>=660;
        tight=split?height<324:height<630;
        minWidth=split?560:320;
        maxWidth=split?1496:840;
        content=Math.max(minWidth,Math.min(width,maxWidth));
        edge=clamp(Math.min(content*(split?.025f:.042f),height*.055f),12,36);
        vertical=tight?(split?4:8):clamp(height*(shortRow?.027f:.021f),shortRow?4:8,28);
        gutter=clamp(content*.022f,12,32);
        pane=split?(content-2*edge-gutter)/2:content-2*edge;
        gap=clamp((height-(shortRow?240:500))*.044f,shortRow&&!tight?6:4,generous?20:14);
        inner=tight?4:clamp((height-(shortRow?240:480))*.034f,shortRow?4:6,22);
        side=clamp(pane*.04f,10,26);
        slider=clamp(height*(split?.146f:.077f),48,78);
        button=clamp(height*(split?.078f:.056f),48,56);
        heading=button+2;
        action=button;
        description=tight?20:shortRow?26:generous?38:30;
        caption=tight?18:generous?30:24;
        brand=clamp(pane*.064f,19,28);
        section=clamp(pane*.049f,16,22);
        body=clamp(pane*.038f,14,16);
        track=clamp(pane*.039f,13,18);
        illustrated=split?height>=476:height>=672;
    }
    // The minimum includes all controls even when a parent row has weighted children.
    int minimumHeight(boolean footer){
        if(!split)return 0;
        return 2*vertical+heading+gap+(footer?button+gap:0)+2*inner+description+slider+
               2*button+caption+(shortRow?0:gap+2*(gap/2));
    }
    // Keep both bottom action rows on one baseline, including while editing.
    int bottomInset(boolean footer){
        if(!split)return inner;
        return clamp(inner+(height-minimumHeight(footer))*.24f,inner,side+8);
    }
}
