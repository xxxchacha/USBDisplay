/* Desktop Duplication supplies a separate pointer only on outputs that need one.
 * Compose the damaged patch in CPU memory. Never write to a read-only D3D map. */
static int reserve_bytes(uint8_t **ptr,size_t *capacity,size_t len) {
    if(len<=*capacity) return 1;
    uint8_t *p=realloc(*ptr,len);
    if(!p) return 0;
    *ptr=p;*capacity=len;
    return 1;
}
static void read_pointer(Capture *s,const DXGI_OUTDUPL_FRAME_INFO *fi) {
    if(fi->LastMouseUpdateTime.QuadPart) s->pointer=fi->PointerPosition;
    if(fi->PointerShapeBufferSize) {
        UINT size=fi->PointerShapeBufferSize,used=0;
        s->shape.Type=0;
        if(size>16*1024*1024 || !reserve_bytes(&s->cursor,&s->cursorCapacity,size))return;
        HRESULT hr=IDXGIOutputDuplication_GetFramePointerShape(s->dup,size,s->cursor,&used,&s->shape);
        if(FAILED(hr)||!s->shape.Width||!s->shape.Height||s->shape.Width>2048||s->shape.Height>4096||
           s->shape.Pitch<(s->shape.Type==DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME?
                          (s->shape.Width+7)/8:s->shape.Width*4) ||
           (uint64_t)s->shape.Pitch*s->shape.Height>size) s->shape.Type=0;
    }
}
static int convert_area(const uint8_t *src,int stride,x264_image_t *out,int x,int y,int w,int h) {
    return ARGBToI420(src,stride,
        out->plane[0]+y*out->i_stride[0]+x,out->i_stride[0],
        out->plane[1]+(y/2)*out->i_stride[1]+x/2,out->i_stride[1],
        out->plane[2]+(y/2)*out->i_stride[2]+x/2,out->i_stride[2],w,h);
}
static void draw_pointer(Capture *s,const uint8_t *src,int stride,x264_image_t *out) {
    if(!s->pointer.Visible||!s->shape.Type||!s->cursor) return;
    int mono=s->shape.Type==DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MONOCHROME;
    int w=s->shape.Width,h=s->shape.Height/(mono?2:1);
    int px=s->pointer.Position.x,py=s->pointer.Position.y,pitch=s->shape.Pitch;
    if(px<=-w||py<=-h||px>=s->sw||py>=s->sh) return;
    int x0=max(0,px)&~1,y0=max(0,py)&~1;
    int x1=min(s->sw,px+w+1)&~1,y1=min(s->sh,py+h+1)&~1;
    int row=(x1-x0)*4;
    if(row<4||y1<=y0||!reserve_bytes(&s->patch,&s->patchCapacity,(size_t)row*(y1-y0)))return;
    for(int y=y0;y<y1;y++) {
        uint8_t *line=s->patch+(y-y0)*row;
        memcpy(line,src+y*stride+x0*4,row);
        if(y<py||y>=py+h) continue;
        const uint8_t *shape=s->cursor+(y-py)*pitch;
        for(int x=max(0,px);x<min(x1,px+w);x++) {
            int i=x-px;
            uint8_t *dst=line+(x-x0)*4;
            if(mono){
                int bit=128>>(i&7);
                uint8_t a=shape[i/8]&bit?255:0,b=shape[i/8+h*pitch]&bit?255:0;
                for(int c=0;c<3;c++) dst[c]=(dst[c]&a)^b;
            }else{
                const uint8_t *p=shape+4*i;
                for(int c=0;c<3;c++){
                    if(s->shape.Type==DXGI_OUTDUPL_POINTER_SHAPE_TYPE_MASKED_COLOR)
                        dst[c]=p[3]?(dst[c]^p[c]):p[c];
                    else dst[c]=(uint8_t)((p[c]*p[3]+dst[c]*(255-p[3])+127)/255);
                }
            }
        }
    }
    convert_area(s->patch,row,out,x0,y0,x1-x0,y1-y0);
}
