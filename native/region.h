/* A dirty rectangle is a readback optimization, never an instruction to drop
 * frames. The staging image is persistent. Round to complete 4:2:0 blocks. */
static void add_rect(RECT *bounds,RECT r,int w,int h) {
    r.left=max(0,r.left);r.top=max(0,r.top);
    r.right=min(w,r.right);r.bottom=min(h,r.bottom);
    if(r.left>=r.right || r.top>=r.bottom) return;
    bounds->left=min(bounds->left,r.left);
    bounds->top=min(bounds->top,r.top);
    bounds->right=max(bounds->right,r.right);
    bounds->bottom=max(bounds->bottom,r.bottom);
}
static void add_cursor(Capture *s,RECT *r) {
    if(!s->pointer.Visible || !s->shape.Type) return;
    int x=s->pointer.Position.x,y=s->pointer.Position.y;
    if(x<=-2048||y<=-4096||x>=s->sw||y>=s->sh)return;
    int mono=s->shape.Type==DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME;
    RECT bounds={x,y,x+(int)s->shape.Width,y+(int)s->shape.Height/(mono?2:1)};
    add_rect(r,bounds,s->sw,s->sh);
}
static RECT changed_area(Capture *s,const DXGI_OUTDUPL_FRAME_INFO *fi) {
    RECT full={0,0,s->sw,s->sh},r={s->sw,s->sh,0,0};
    add_cursor(s,&r);
    read_pointer(s,fi);
    add_cursor(s,&r);
    if(!s->pts || fi->ProtectedContentMaskedOut) return full;
    if(fi->LastPresentTime.QuadPart) {
        RECT dirty[192];
        DXGI_OUTDUPL_MOVE_RECT moved[1];
        UINT n=0;
        // Window moves, scrolling, missing or large metadata use a full refresh.
        if(!fi->TotalMetadataBufferSize || fi->TotalMetadataBufferSize>sizeof(dirty) ||
           FAILED(IDXGIOutputDuplication_GetFrameMoveRects(s->dup,sizeof(moved),moved,&n)) || n ||
           FAILED(IDXGIOutputDuplication_GetFrameDirtyRects(s->dup,sizeof(dirty),dirty,&n)) ||
           !n || n>sizeof(dirty) || n%sizeof(RECT)) return full;
        for(UINT i=0;i<n/sizeof(RECT);i++)add_rect(&r,dirty[i],s->sw,s->sh);
    }
    if(r.left>=r.right||r.top>=r.bottom) return full;
    r.left&=~1;r.top&=~1;r.right=(r.right+1)&~1;r.bottom=(r.bottom+1)&~1;
    return r;
}
static HRESULT convert_region(Capture *s,const uint8_t *src,int pitch,x264_image_t *img,RECT r){
    if(!src || pitch<s->sw*4 || convert_area(src+r.top*pitch+r.left*4,pitch,img,
        r.left,r.top,r.right-r.left,r.bottom-r.top))return HR_BAD_STREAM;
    draw_pointer(s,src,pitch,img);
    return S_OK;
}
