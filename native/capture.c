/* Low latency, single-owner desktop capture. Only the selected DXGI output is opened.
 * The C# caller copies each packet before the next encoder call, with no frame FIFO. */
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <x264.h>
#include <libyuv/convert.h>
#include <libyuv/scale.h>

#define API __declspec(dllexport)
#define DROP(t,o) do { if(o) { t##_Release(o); (o)=NULL; } } while(0)
#define TRY(call) do { hr=(call); if(FAILED(hr)) goto done; } while(0)
#define HR_BAD_STREAM ((HRESULT)0x80040001)
#define HR_NO_OUTPUT ((HRESULT)0x80040002)
#define HR_LAYOUT ((HRESULT)0x80040003)

typedef struct {
    ID3D11Device *device;
    ID3D11DeviceContext *context;
    IDXGIOutputDuplication *dup;
    ID3D11Texture2D *staging;
    int held,sw,sh,w,h,fps,systemMemory;
    DXGI_OUTDUPL_POINTER_POSITION pointer;
    DXGI_OUTDUPL_POINTER_SHAPE_INFO shape;
    uint8_t *cursor,*patch;
    size_t cursorCapacity,patchCapacity;
    x264_t *encoder;
    x264_picture_t pic,raw;
    int64_t freq,deadline,pts,previous;
    HANDLE timer;
    int synthetic,refresh;
} Capture;

static int64_t clock_now(void) {
    LARGE_INTEGER t;
    QueryPerformanceCounter(&t);
    return t.QuadPart;
}

API void ud_close(Capture *s) {
    if(!s) return;
    if(s->held) IDXGIOutputDuplication_ReleaseFrame(s->dup);
    DROP(ID3D11Texture2D,s->staging);
    DROP(IDXGIOutputDuplication,s->dup);
    DROP(ID3D11DeviceContext,s->context);
    DROP(ID3D11Device,s->device);
    if(s->encoder) x264_encoder_close(s->encoder);
    if(s->pic.img.plane[0]) x264_picture_clean(&s->pic);
    if(s->raw.img.plane[0]) x264_picture_clean(&s->raw);
    if(s->timer) CloseHandle(s->timer);
    free(s->cursor);
    free(s->patch);
    free(s);
}

static HRESULT open_output(Capture *s,const WCHAR *name) {
    IDXGIFactory1 *factory=NULL;
    IDXGIAdapter1 *adapter=NULL;
    IDXGIOutput *output=NULL;
    IDXGIOutput1 *output1=NULL;
    HRESULT hr;
    TRY(CreateDXGIFactory1(&IID_IDXGIFactory1,(void**)&factory));
    for(UINT i=0;i<32;i++) {
        if(IDXGIFactory1_EnumAdapters1(factory,i,&adapter)!=S_OK) break;
        for(UINT j=0;j<64;j++) {
            if(IDXGIAdapter1_EnumOutputs(adapter,j,&output)!=S_OK) break;
            DXGI_OUTPUT_DESC desc;
            if(SUCCEEDED(IDXGIOutput_GetDesc(output,&desc)) && desc.AttachedToDesktop &&
               !lstrcmpiW(desc.DeviceName,name)) {
                if(desc.Rotation!=DXGI_MODE_ROTATION_IDENTITY ||
                   (desc.DesktopCoordinates.right-desc.DesktopCoordinates.left)!=s->sw ||
                   (desc.DesktopCoordinates.bottom-desc.DesktopCoordinates.top)!=s->sh) {
                    hr=HR_LAYOUT;goto done;
                }
                TRY(IDXGIOutput_QueryInterface(output,&IID_IDXGIOutput1,(void**)&output1));
                TRY(D3D11CreateDevice((IDXGIAdapter*)adapter,D3D_DRIVER_TYPE_UNKNOWN,NULL,
                    D3D11_CREATE_DEVICE_BGRA_SUPPORT,NULL,0,D3D11_SDK_VERSION,&s->device,NULL,&s->context));
                TRY(IDXGIOutput1_DuplicateOutput(output1,(IUnknown*)s->device,&s->dup));
                DXGI_OUTDUPL_DESC dd;
                IDXGIOutputDuplication_GetDesc(s->dup,&dd);
                s->systemMemory=dd.DesktopImageInSystemMemory;
                if(dd.ModeDesc.Width!=(UINT)s->sw || dd.ModeDesc.Height!=(UINT)s->sh ||
                   dd.ModeDesc.Format!=DXGI_FORMAT_B8G8R8A8_UNORM) {hr=HR_LAYOUT;goto done;}
                D3D11_TEXTURE2D_DESC d={0};
                d.Width=s->sw;d.Height=s->sh;
                d.MipLevels=1;d.ArraySize=1;
                d.Format=DXGI_FORMAT_B8G8R8A8_UNORM;d.SampleDesc.Count=1;
                d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
                TRY(ID3D11Device_CreateTexture2D(s->device,&d,NULL,&s->staging));
                goto done;
            }
            DROP(IDXGIOutput,output);
        }
        DROP(IDXGIAdapter1,adapter);
    }
    hr=HR_NO_OUTPUT;
done:
    DROP(IDXGIOutput1,output1);
    DROP(IDXGIOutput,output);
    DROP(IDXGIAdapter1,adapter);
    DROP(IDXGIFactory1,factory);
    return hr;
}

API HRESULT ud_open(const WCHAR *name,int sw,int sh,int w,int h,int fps,int kbps,int threads,Capture **session) {
    if(!session) return E_POINTER;
    *session=NULL;
    if(sw<16||sh<16||sw>8192||sh>8192||w<16||h<16||w>sw||h>sh||w>4096||h>4096||
       ((sw|sh|w|h)&1)||fps<1||fps>240||kbps<100||kbps>200000||threads<1||threads>16)
        return E_INVALIDARG;
    Capture *s=calloc(1,sizeof(*s));
    if(!s) return E_OUTOFMEMORY;
    LARGE_INTEGER freq;
    QueryPerformanceFrequency(&freq);
    s->freq=freq.QuadPart;
    s->sw=sw;s->sh=sh;s->w=w;s->h=h;s->fps=fps;
    HRESULT hr=S_OK;
    if(name) TRY(open_output(s,name));
    else s->synthetic=1; // Generated color bars for offline regression tests.
    s->timer=CreateWaitableTimerExW(NULL,NULL,2,TIMER_ALL_ACCESS);
    x264_param_t p;
    if(x264_param_default_preset(&p,"ultrafast","zerolatency")<0) {hr=HR_BAD_STREAM;goto done;}
    p.i_width=w;p.i_height=h;p.i_csp=X264_CSP_I420;
    p.i_fps_num=fps;p.i_fps_den=1;p.i_timebase_num=1;p.i_timebase_den=fps;
    p.b_vfr_input=0;p.i_bframe=0;p.i_keyint_max=fps;p.i_frame_reference=1;
    p.b_sliced_threads=1;p.i_threads=threads;p.i_sync_lookahead=0;p.rc.i_lookahead=0;
    p.rc.i_rc_method=X264_RC_ABR;p.rc.i_bitrate=kbps;
    p.rc.i_vbv_max_bitrate=kbps;p.rc.i_vbv_buffer_size=(kbps*2+fps-1)/fps;
    p.b_annexb=1;p.b_repeat_headers=0;p.i_log_level=X264_LOG_ERROR;
    p.vui.i_colmatrix=6;p.vui.b_fullrange=0;
    if(x264_picture_alloc(&s->pic,X264_CSP_I420,w,h)<0 ||
       ((sw!=w||sh!=h) && x264_picture_alloc(&s->raw,X264_CSP_I420,sw,sh)<0)) {
        hr=E_OUTOFMEMORY;goto done;
    }
    s->encoder=x264_encoder_open(&p);
    if(!s->encoder||x264_encoder_maximum_delayed_frames(s->encoder)!=0) {hr=HR_BAD_STREAM;goto done;}
    *session=s;
done:
    if(FAILED(hr)) ud_close(s);
    return hr;
}

/* x264 owns this contiguous Annex B memory until the next encode call. */
API HRESULT ud_headers(Capture *s,const uint8_t **data,int *length) {
    if(!s||!data||!length) return E_POINTER;
    x264_nal_t *nal;
    int count=0;
    if(x264_encoder_headers(s->encoder,&nal,&count)<=0 || count<2 ||
       nal[0].i_type!=NAL_SPS || nal[1].i_type!=NAL_PPS) return HR_BAD_STREAM;
    *data=nal[0].p_payload;*length=nal[0].i_payload+nal[1].i_payload;
    return S_OK;
}

#include "cursor.h"
#include "region.h"


static void bars(Capture *s,x264_image_t *img) {
    for(int i=0;i<3;i++){
        int w=s->sw>>!!i,h=s->sh>>!!i;
        int x=(s->pts*13)%w,n=min(w-x,w/6);
        for(int y=0;y<h;y++){
            uint8_t *dst=img->plane[i]+y*img->i_stride[i];
            memset(dst,i?128:20,w);
            memset(dst+x,i==0?185:i==1?133:64,n);
        }
    }
}

/* Pace fast cursor-only updates without sleeping a full 15.6 ms scheduler tick.
 * At the source refresh rate the wait is normally just AcquireNextFrame. */
static void pace(Capture *s) {
    int64_t ticks=s->deadline-clock_now();
    if(ticks<=s->freq/8000)return;
    LARGE_INTEGER due;
    due.QuadPart=-(ticks*10000000/s->freq);
    if(s->timer && SetWaitableTimer(s->timer,&due,0,NULL,NULL,FALSE))
        WaitForSingleObject(s->timer,50);
    else if(ticks*1000/s->freq>=1) Sleep((DWORD)(ticks*1000/s->freq));
}

/* S_FALSE means no new desktop or cursor. The last image is resent after a
 * short idle interval so the receiver and its liveness checks remain active. */
static HRESULT capture(Capture *s,x264_image_t *img,int64_t *times) {
    DXGI_OUTDUPL_FRAME_INFO fi={0};
    IDXGIResource *resource=NULL;
    ID3D11Texture2D *texture=NULL;
    HRESULT hr;
    pace(s);
    if(s->held) {
        s->held=0;
        TRY(IDXGIOutputDuplication_ReleaseFrame(s->dup));
    }
    hr=IDXGIOutputDuplication_AcquireNextFrame(s->dup,16,&fi,&resource);
    if(hr==DXGI_ERROR_WAIT_TIMEOUT) return S_FALSE;
    if(FAILED(hr))return hr;
    s->held=1;
    int64_t now=clock_now(),period=s->freq/s->fps;
    s->deadline=max(s->deadline+period,now-period/3);
    if(times) {
        times[0]=fi.LastPresentTime.QuadPart?fi.LastPresentTime.QuadPart:fi.LastMouseUpdateTime.QuadPart;
        times[1]=now;
        times[5]=fi.AccumulatedFrames;
    }
    RECT r=changed_area(s,&fi);
    if(s->systemMemory) {
        DXGI_MAPPED_RECT locked;
        hr=IDXGIOutputDuplication_MapDesktopSurface(s->dup,&locked);
        if(SUCCEEDED(hr)) {
            if(times) times[2]=clock_now();
            hr=convert_region(s,locked.pBits,locked.Pitch,img,r);
            IDXGIOutputDuplication_UnMapDesktopSurface(s->dup);
            goto done;
        }
        s->systemMemory=0;
    }
    TRY(IDXGIResource_QueryInterface(resource,&IID_ID3D11Texture2D,(void**)&texture));
    if(r.right-r.left==s->sw && r.bottom-r.top==s->sh)
        ID3D11DeviceContext_CopyResource(s->context,(ID3D11Resource*)s->staging,(ID3D11Resource*)texture);
    else {
        D3D11_BOX box={r.left,r.top,0,r.right,r.bottom,1};
        ID3D11DeviceContext_CopySubresourceRegion(s->context,(ID3D11Resource*)s->staging,
            0,r.left,r.top,0,(ID3D11Resource*)texture,0,&box);
    }
    D3D11_MAPPED_SUBRESOURCE map;
    TRY(ID3D11DeviceContext_Map(s->context,(ID3D11Resource*)s->staging,0,D3D11_MAP_READ,0,&map));
    if(times)times[2]=clock_now();
    hr=convert_region(s,map.pData,map.RowPitch,img,r);
    ID3D11DeviceContext_Unmap(s->context,(ID3D11Resource*)s->staging,0);
done:
    DROP(ID3D11Texture2D,texture);
    DROP(IDXGIResource,resource);
    return hr;
}

/* The stream thread owns both functions. Resume without giving up DXGI
 * ownership or resetting the x264 parameter sets and sequence numbers. */
API void ud_keyframe(Capture *s) {
    if(s) s->refresh=1;
}

API HRESULT ud_next(Capture *s,const uint8_t **data,int *length,int64_t *times) {
    if(!s||!data||!length) return E_POINTER;
    *data=NULL;*length=0;
    if(times)memset(times,0,6*sizeof(int64_t));
    x264_image_t *dst=&s->pic.img;
    x264_image_t *src=s->raw.img.plane[0]?&s->raw.img:dst;
    HRESULT hr=S_OK;
    if(s->synthetic) bars(s,src);
    else hr=capture(s,src,times);
    if(FAILED(hr))return hr;
    if(hr==S_FALSE && (!s->pts || (!s->refresh && clock_now()-s->previous<s->freq/4))) return S_FALSE;
    if(hr==S_OK && src!=dst && I420Scale(
        src->plane[0],src->i_stride[0],src->plane[1],src->i_stride[1],src->plane[2],src->i_stride[2],s->sw,s->sh,
        dst->plane[0],dst->i_stride[0],dst->plane[1],dst->i_stride[1],dst->plane[2],dst->i_stride[2],s->w,s->h,kFilterBilinear))
        return HR_BAD_STREAM;
    if(times)times[3]=clock_now();
    x264_nal_t *nal;
    x264_picture_t out;
    int count=0;
    s->pic.i_pts=s->pts++;
    s->pic.i_type=s->refresh?X264_TYPE_IDR:X264_TYPE_AUTO;
    s->refresh=0;
    int size=x264_encoder_encode(s->encoder,&nal,&count,&s->pic,&out);
    if(size<=0 || count<1 || out.i_pts!=s->pic.i_pts) return HR_BAD_STREAM;
    *length=size;*data=nal[0].p_payload;
    s->previous=clock_now();
    if(times)times[4]=s->previous;
    return S_OK;
}
