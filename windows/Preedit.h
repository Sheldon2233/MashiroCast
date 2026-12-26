// SDL returns IME preedit separately from committed text. Windows draws the
// candidate list. Show only the pending text, locally, above the last tap.
// An owned, nonactivating window avoids adding work to video presentation.
#pragma once

static struct {
    HWND hwnd;
    HFONT font;
    int em,count,caret,offset;
    bool notice;
    WCHAR text[512];
} preview;

static LRESULT CALLBACK mc_preview_proc(HWND hwnd,UINT msg,WPARAM wp,LPARAM lp) {
    if(msg==WM_TIMER && wp==37 && preview.notice){
        KillTimer(hwnd,37);
        ShowWindow(hwnd,SW_HIDE);
        SecureZeroMemory(preview.text,sizeof(preview.text));
        preview.count=0;
        preview.notice=false;
        return 0;
    }
    if(msg==WM_NCHITTEST)return HTTRANSPARENT;
    if(msg==WM_MOUSEACTIVATE)return MA_NOACTIVATE;
    if(msg==WM_ERASEBKGND)return 1;
    if(msg!=WM_PAINT)return DefWindowProcW(hwnd,msg,wp,lp);
    PAINTSTRUCT paint;
    HDC dc=BeginPaint(hwnd,&paint);
    RECT r;
    GetClientRect(hwnd,&r);
    HGDIOBJ old=SelectObject(dc,preview.font);
    SetBkMode(dc,TRANSPARENT);
    SetTextColor(dc,RGB(44,36,59));
    HBRUSH brush=(HBRUSH)GetStockObject(DC_BRUSH);
    SetDCBrushColor(dc,RGB(241,235,255));
    FillRect(dc,&r,brush);
    int pad=preview.em*2/3;
    r.left+=pad;
    r.right-=pad;
    IntersectClipRect(dc,r.left,0,r.right,r.bottom);
    r.left-=preview.offset;
    DrawTextW(dc,preview.text,preview.count,&r,DT_SINGLELINE|DT_VCENTER|DT_NOPREFIX|DT_NOCLIP);
    int x=r.left+preview.caret;
    RECT caret={x,(r.bottom-preview.em)/2,x+1+preview.em/16,(r.bottom+preview.em)/2};
    SetDCBrushColor(dc,RGB(103,80,164));
    if(!preview.notice)FillRect(dc,&caret,brush);
    SelectObject(dc,old);
    EndPaint(hwnd,&paint);
    return 0;
}

static void mc_preview_close(void) {
    if(preview.hwnd)DestroyWindow(preview.hwnd);
    if(preview.font)DeleteObject(preview.font);
    SecureZeroMemory(&preview,sizeof(preview));
}

void mc_preedit(SDL_Window *win,const char *text,int cursor) {
    if(preview.hwnd && preview.notice){
        KillTimer(preview.hwnd,37);
        preview.notice=false;
    }
    if(!text || !*text || !owner || GetForegroundWindow()!=owner || GetFocus()!=owner){
        if(preview.hwnd)ShowWindow(preview.hwnd,SW_HIDE);
        SecureZeroMemory(preview.text,sizeof(preview.text));
        preview.count=0;
        return;
    }
    int em=(int)(SDL_GetWindowDisplayScale(win)*16+0.5f);
    if(em<14)em=14;
    if(em!=preview.em)mc_preview_close();
    if(!preview.hwnd){
        WNDCLASSW wc={0};
        wc.lpfnWndProc=mc_preview_proc;
        wc.hInstance=GetModuleHandleW(NULL);
        wc.lpszClassName=L"MashiroCast.Preedit";
        if(!RegisterClassW(&wc) && GetLastError()!=ERROR_CLASS_ALREADY_EXISTS)return;
        preview.hwnd=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TRANSPARENT,
            wc.lpszClassName,L"",WS_POPUP,0,0,0,0,owner,NULL,wc.hInstance,NULL);
        if(!preview.hwnd)return;
        preview.em=em;
        preview.font=CreateFontW(-em,0,0,0,FW_MEDIUM,FALSE,FALSE,FALSE,DEFAULT_CHARSET,
            OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
        if(!preview.font){mc_preview_close();return;}
    }
    SecureZeroMemory(preview.text,sizeof(preview.text));
    preview.notice=cursor==-2;
    preview.count=MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,text,-1,preview.text,512)-1;
    if(preview.count<1){mc_preview_close();return;}
    // SDL's start position counts code points. GDI counts UTF-16 units.
    int at=0;
    if(cursor<0)at=preview.count;
    else while(at<preview.count && cursor-->0){
        if(preview.text[at]>=0xd800 && preview.text[at]<=0xdbff)++at;
        ++at;
    }
    HDC dc=GetDC(preview.hwnd);
    HGDIOBJ old=SelectObject(dc,preview.font);
    SIZE size={0},prefix={0};
    GetTextExtentPoint32W(dc,preview.text,preview.count,&size);
    if(at)GetTextExtentPoint32W(dc,preview.text,at,&prefix);
    SelectObject(dc,old);
    ReleaseDC(preview.hwnd,dc);
    int pad=em*2/3,width=size.cx+2*pad+4,height=em*2;
    if(width>em*26)width=em*26;
    preview.caret=prefix.cx;
    preview.offset=prefix.cx>width-2*pad-4?prefix.cx-width+2*pad+4:0;
    SDL_Rect area={0};
    int column;
    SDL_GetTextInputArea(win,&area,&column);
    float density=SDL_GetWindowPixelDensity(win);
    POINT pt={(LONG)(area.x*density),(LONG)(area.y*density)};
    ClientToScreen(owner,&pt);
    MONITORINFO screen={.cbSize=sizeof(screen)};
    if(!GetMonitorInfoW(MonitorFromPoint(pt,MONITOR_DEFAULTTONEAREST),&screen))return;
    int x=pt.x-pad,y=pt.y-height-em/3;
    if(x+width>screen.rcWork.right)x=screen.rcWork.right-width;
    if(x<screen.rcWork.left)x=screen.rcWork.left;
    if(y<screen.rcWork.top)y=screen.rcWork.top;
    if(y+height>screen.rcWork.bottom)y=screen.rcWork.bottom-height;
    HRGN clip=CreateRoundRectRgn(0,0,width+1,height+1,em,em);
    if(clip && !SetWindowRgn(preview.hwnd,clip,FALSE))DeleteObject(clip);
    SetWindowPos(preview.hwnd,HWND_TOP,x,y,width,height,SWP_NOACTIVATE|SWP_SHOWWINDOW);
    InvalidateRect(preview.hwnd,NULL,FALSE);
    UpdateWindow(preview.hwnd);
    if(preview.notice && !SetTimer(preview.hwnd,37,1700,NULL))ShowWindow(preview.hwnd,SW_HIDE);
}
