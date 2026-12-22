/* USBDisplay receiver. Decode one framed H.264 packet and present directly to
 * the child HWND. No desktop readback, re-encoding or queued UI bitmaps. */
#define COBJMACROS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <stdint.h>
#include <stdlib.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi1_2.h>
#include <libavcodec/avcodec.h>

#define API __declspec(dllexport)
#define TRY(x) do {hr=(x);if(FAILED(hr))goto done;}while(0)
#define DROP(type,x) do{if(x){type##_Release((x));(x)=NULL;}}while(0)

typedef struct {
    AVCodecContext *decoder;
    AVPacket *packet;
    AVFrame *frame;
    HWND window;
    ID3D11Device *device;
    ID3D11DeviceContext *ctx;
    IDXGISwapChain *swap;
    ID3D11RenderTargetView *target;
    ID3D11VertexShader *vs;
    ID3D11PixelShader *ps[4];
    ID3D11SamplerState *sampler;
    ID3D11Texture2D *plane[3];
    ID3D11ShaderResourceView *views[3];
    int width,height,vw,vh;
} View;

static const char shader[]=
    "struct V {float4 pos: SV_POSITION; float2 uv:TEXCOORD0;};"
    "V vs(uint id:SV_VertexID) {V v; v.uv=float2((id<<1)&2,id&2);"
    "v.pos=float4(v.uv.x*2-1,1-v.uv.y*2,0,1);return v;}"
    "Texture2D ty:register(t0); Texture2D tu:register(t1); Texture2D tv:register(t2);"
    "SamplerState sm:register(s0);"
    "float4 ps(V v):SV_TARGET {float y=ty.Sample(sm,v.uv).r;"
    "float u=tu.Sample(sm,v.uv).r-128.0/255;float b=tv.Sample(sm,v.uv).r-128.0/255;"
    "if(!FULL){y=(y-16.0/255)*255.0/219;u*=255.0/224;b*=255.0/224;}"
    "float3 c=HD?float3(1.5748*b,-.18732*u-.46812*b,1.8556*u):"
    "float3(1.402*b,-.344136*u-.714136*b,1.772*u);return float4(saturate(y+c),1);}";

static void drop_planes(View *v){
    for(int i=0;i<3;i++){
        DROP(ID3D11ShaderResourceView,v->views[i]);
        DROP(ID3D11Texture2D,v->plane[i]);
    }
}
API void view_free(View *v){
    if(!v)return;
    av_packet_free(&v->packet);
    av_frame_free(&v->frame);
    avcodec_free_context(&v->decoder);
    if(v->ctx)ID3D11DeviceContext_ClearState(v->ctx);
    drop_planes(v);
    DROP(ID3D11RenderTargetView,v->target);
    DROP(ID3D11SamplerState,v->sampler);
    DROP(ID3D11VertexShader,v->vs);
    for(int i=0;i<4;i++)DROP(ID3D11PixelShader,v->ps[i]);
    DROP(IDXGISwapChain,v->swap);
    DROP(ID3D11DeviceContext,v->ctx);
    DROP(ID3D11Device,v->device);
    free(v);
}
static HRESULT graphics(View *v){
    HRESULT hr;
    ID3DBlob *compiled=NULL;
    IDXGIDevice1 *latency=NULL;
    DXGI_SWAP_CHAIN_DESC sd={0};
    sd.BufferDesc.Format=DXGI_FORMAT_B8G8R8A8_UNORM;
    sd.BufferDesc.Width=16;sd.BufferDesc.Height=16;
    sd.BufferUsage=DXGI_USAGE_RENDER_TARGET_OUTPUT;sd.SampleDesc.Count=1;
    sd.BufferCount=2;sd.SwapEffect=DXGI_SWAP_EFFECT_FLIP_DISCARD;
    sd.OutputWindow=v->window;sd.Windowed=TRUE;
    hr=D3D11CreateDeviceAndSwapChain(NULL,D3D_DRIVER_TYPE_HARDWARE,NULL,0,NULL,0,
        D3D11_SDK_VERSION,&sd,&v->swap,&v->device,NULL,&v->ctx);
    if(FAILED(hr)){
        TRY(D3D11CreateDeviceAndSwapChain(NULL,D3D_DRIVER_TYPE_WARP,NULL,0,NULL,0,
            D3D11_SDK_VERSION,&sd,&v->swap,&v->device,NULL,&v->ctx));
    }
    if(SUCCEEDED(ID3D11Device_QueryInterface(v->device,&IID_IDXGIDevice1,(void**)&latency)))
        IDXGIDevice1_SetMaximumFrameLatency(latency,1);
    for(int i=-1;i<4;i++){
        D3D_SHADER_MACRO defines[]={{"HD",i&1?"1":"0"},{"FULL",i&2?"1":"0"},{NULL,NULL}};
        TRY(D3DCompile(shader,sizeof(shader)-1,NULL,defines,NULL,i<0?"vs":"ps",i<0?"vs_4_0":"ps_4_0",
            D3DCOMPILE_OPTIMIZATION_LEVEL3,0,&compiled,NULL));
        void *code=ID3D10Blob_GetBufferPointer(compiled);
        size_t bytes=ID3D10Blob_GetBufferSize(compiled);
        if(i<0)TRY(ID3D11Device_CreateVertexShader(v->device,code,bytes,NULL,&v->vs));
        else TRY(ID3D11Device_CreatePixelShader(v->device,code,bytes,NULL,&v->ps[i]));
        DROP(ID3D10Blob,compiled);
    }
    D3D11_SAMPLER_DESC d={0};
    d.AddressU=d.AddressV=d.AddressW=D3D11_TEXTURE_ADDRESS_CLAMP;
    d.Filter=D3D11_FILTER_MIN_MAG_LINEAR_MIP_POINT;
    d.ComparisonFunc=D3D11_COMPARISON_NEVER;d.MaxLOD=D3D11_FLOAT32_MAX;
    TRY(ID3D11Device_CreateSamplerState(v->device,&d,&v->sampler));
done:
    DROP(ID3D10Blob,compiled);
    DROP(IDXGIDevice1,latency);
    return hr;
}

API HRESULT view_new(HWND window,View **out){
    if(!out)return E_POINTER;
    *out=NULL;
    View *v=calloc(1,sizeof(*v));
    if(!v)return E_OUTOFMEMORY;
    v->window=window;
    HRESULT hr=E_OUTOFMEMORY;
    const AVCodec *codec=avcodec_find_decoder(AV_CODEC_ID_H264);
    if(!codec){hr=E_NOTIMPL;goto done;}
    v->decoder=avcodec_alloc_context3(codec);
    v->packet=av_packet_alloc();v->frame=av_frame_alloc();
    if(!v->decoder||!v->frame||!v->packet)goto done;
    v->decoder->flags|=AV_CODEC_FLAG_LOW_DELAY;
    v->decoder->thread_type=FF_THREAD_SLICE;
    v->decoder->thread_count=4;
    v->decoder->max_pixels=4096LL*4096;
    v->decoder->pkt_timebase=(AVRational){1,1000000};
    if(avcodec_open2(v->decoder,codec,NULL)<0){hr=E_FAIL;goto done;}
    if(window)TRY(graphics(v));
    *out=v;return S_OK;
done:
    view_free(v);
    return hr;
}

static HRESULT draw(View *v,AVFrame *f){
    RECT client;
    if(!GetClientRect(v->window,&client))return E_HANDLE;
    int w=client.right,h=client.bottom;
    if(w<=0||h<=0)return S_FALSE;
    HRESULT hr=S_OK;
    ID3D11Texture2D *buffer=NULL;
    ID3D11DeviceContext *ctx=v->ctx;
    if(v->vw!=w||v->vh!=h){
        ID3D11DeviceContext_OMSetRenderTargets(ctx,0,NULL,NULL);
        DROP(ID3D11RenderTargetView,v->target);
        TRY(IDXGISwapChain_ResizeBuffers(v->swap,0,w,h,DXGI_FORMAT_UNKNOWN,0));
        TRY(IDXGISwapChain_GetBuffer(v->swap,0,&IID_ID3D11Texture2D,(void**)&buffer));
        TRY(ID3D11Device_CreateRenderTargetView(v->device,(ID3D11Resource*)buffer,NULL,&v->target));
        v->vw=w;v->vh=h;
    }
    if(v->width!=f->width||v->height!=f->height){
        drop_planes(v);
        for(int i=0;i<3;i++){
            D3D11_TEXTURE2D_DESC td={0};
            td.Width=i?(f->width+1)/2:f->width;td.Height=i?(f->height+1)/2:f->height;
            td.Format=DXGI_FORMAT_R8_UNORM;td.SampleDesc.Count=1;td.ArraySize=1;td.MipLevels=1;
            td.BindFlags=D3D11_BIND_SHADER_RESOURCE;td.Usage=D3D11_USAGE_DEFAULT;
            TRY(ID3D11Device_CreateTexture2D(v->device,&td,NULL,&v->plane[i]));
            TRY(ID3D11Device_CreateShaderResourceView(v->device,(ID3D11Resource*)v->plane[i],NULL,&v->views[i]));
        }
        v->width=f->width;v->height=f->height;
    }
    for(int i=0;i<3;i++){
        if(f->linesize[i]<(i?(v->width+1)/2:v->width))return E_INVALIDARG;
        ID3D11DeviceContext_UpdateSubresource(ctx,(ID3D11Resource*)v->plane[i],0,NULL,f->data[i],f->linesize[i],0);
    }
    float scale=min((float)w/v->width,(float)h/v->height);
    float a=scale*v->width,b=scale*v->height;
    D3D11_VIEWPORT viewport={(w-a)*.5f,(h-b)*.5f,a,b,0,1};
    const float bg[]={.013f,.035f,.05f,1};
    ID3D11DeviceContext_OMSetRenderTargets(ctx,1,&v->target,NULL);
    ID3D11DeviceContext_ClearRenderTargetView(ctx,v->target,bg);
    ID3D11DeviceContext_RSSetViewports(ctx,1,&viewport);
    ID3D11DeviceContext_IASetPrimitiveTopology(ctx,D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ID3D11DeviceContext_VSSetShader(ctx,v->vs,NULL,0);
    int mode=(f->colorspace==AVCOL_SPC_BT709)|((f->color_range==AVCOL_RANGE_JPEG)<<1);
    ID3D11DeviceContext_PSSetShader(ctx,v->ps[mode],NULL,0);
    ID3D11DeviceContext_PSSetShaderResources(ctx,0,3,v->views);
    ID3D11DeviceContext_PSSetSamplers(ctx,0,1,&v->sampler);
    ID3D11DeviceContext_Draw(ctx,3,0);
    hr=IDXGISwapChain_Present(v->swap,0,DXGI_PRESENT_DO_NOT_WAIT);
    if(hr==DXGI_ERROR_WAS_STILL_DRAWING || hr==DXGI_STATUS_OCCLUDED)hr=S_FALSE;
done:
    DROP(ID3D11Texture2D,buffer);
    return hr;
}

API HRESULT view_packet(View *v,const uint8_t *data,int len,int64_t pts,int64_t *shown,int *width,int *height){
    if(!v||!data||len<=0||len>8388608||!shown||!width||!height)return E_INVALIDARG;
    *shown=-1;
    av_packet_unref(v->packet);
    if(av_new_packet(v->packet,len)<0)return E_OUTOFMEMORY;
    memcpy(v->packet->data,data,len);v->packet->pts=pts;v->packet->dts=pts;
    if(avcodec_send_packet(v->decoder,v->packet)<0)return (HRESULT)0x80040210;
    for(;;){
        AVFrame *f=v->frame;
        int r=avcodec_receive_frame(v->decoder,f);
        if(r==AVERROR(EAGAIN)||r==AVERROR_EOF)return S_OK;
        if(r<0)return (HRESULT)0x80040211;
        if((f->format!=AV_PIX_FMT_YUV420P && f->format!=AV_PIX_FMT_YUVJ420P)||
           f->width<2||f->height<2||f->width>4096||f->height>4096)return (HRESULT)0x80040212;
        HRESULT hr=v->window?draw(v,f):S_OK;
        if(hr==S_OK){*shown=f->pts;*width=f->width;*height=f->height;}
        av_frame_unref(f);
        if(FAILED(hr))return hr;
    }
}
