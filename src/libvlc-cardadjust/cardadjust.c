/* A libVLC 3 "adjust" filter (brightness, contrast, saturation, hue, gamma) for pictures that stay on the graphics card, with
 * our own shaders: the colours are the ones the app's converter gives (ColorTransform in FrameConverter.cs).
 *
 * libVLC's own one (d3d11_filters) leaves the work to the driver's video processor. On a Radeon 10-bit films turned solid
 * green, 8-bit ones got other colours on every make of card, hue turned the other way and gamma did nothing.
 *
 * Plain Direct3D 11: a full-screen triangle per plane, drawn to a texture of our own in the film's format (NV12 or P010) and
 * copied into the output picture. All settings neutral: the picture goes through as it came.
 *
 * It never refuses a picture on the card, as libVLC would take its own filter then. If it can't work it lets the pictures
 * through unchanged and says so: the app makes an integer variable "card-adjust" on the player, which becomes 1 when this
 * works and 2 when it can't. The app's settings are next to it ("card-hue" and so on), because libVLC's filter for the
 * processor is given other numbers under the usual names. Without the app those usual names count.
 *
 * Build: see build.ps1. LGPL-2.1-or-later, like the rest of the project and libVLC. The structures below are libVLC 3.0's
 * (modules/video_chroma/d3d11_fmt.h, modules/codec/avcodec/va_surface.h); its plugins share them without a public header. */
#define MODULE_STRING "cardadjust" /* here, because Windows PowerShell drops the quotes from an argument */
#include <winsock2.h>
int poll(struct pollfd *, unsigned, int); /* named by an inline function in vlc_threads.h, never called */

#include <vlc_common.h>
#include <vlc_plugin.h>
#include <vlc_filter.h>
#include <vlc_picture.h>
#include <math.h>
#define COBJMACROS
#include <initguid.h>
#include <d3d11.h>
#include <d3dcompiler.h>

DEFINE_GUID(GUID_CONTEXT_MUTEX, 0x472e8835, 0x3f8e, 0x4f93, 0xa0, 0xcb, 0x25, 0x79, 0x77, 0x6c, 0xed, 0x86);

#define MAX_VIEW 4
struct picture_sys_t
{
    ID3D11VideoDecoderOutputView *decoder;
    ID3D11Resource *resource[MAX_VIEW];
    ID3D11DeviceContext *context;
    unsigned slice_index;
    ID3D11VideoProcessorInputView *processorInput;
    ID3D11VideoProcessorOutputView *processorOutput;
    ID3D11ShaderResourceView *resourceView[MAX_VIEW];
    DXGI_FORMAT formatTexture;
};
struct va_pic_context { picture_context_t s; void *va_surface; struct picture_sys_t picsys; };

enum { WORKS = 1, FAILED_ = 2 };
enum { CONTRAST, BRIGHTNESS, HUE, SATURATION, GAMMA, VALUES };
static const char *const own[VALUES] = { "card-contrast", "card-brightness", "card-hue", "card-saturation", "card-gamma" };
static const char *const usual[VALUES + 1] = { "contrast", "brightness", "hue", "saturation", "gamma", NULL };

struct constants { float black, span, slope, start, power, middle, a, b; };

struct filter_sys_t
{
    vlc_object_t *app; /* the player, if the app made its variables there; it outlives its outputs */

    bool ready;
    int missed;      /* output pictures that were not to be had, in a row */
    int later;       /* test runs: pictures until it stops working; 0: never */
    bool no_picture; /* and then for want of output pictures, not of the card */
    HANDLE mutex; /* libVLC's, around everything done with the context; NULL when there is none */
    ID3D11Device *device;
    ID3D11DeviceContext *context;
    D3D11_TEXTURE2D_DESC desc;
    ID3D11Texture2D *target, *copy;    /* copy: only for pictures a shader can't read where they are */
    ID3D11RenderTargetView *plane[2];
    ID3D11ShaderResourceView *copy_view[2];
    ID3D11VertexShader *vertex;
    ID3D11PixelShader *pixel[2][2];    /* [luma, chroma][texture, slice of an array] */
    ID3D11Buffer *constants;
};

static const char shader[] =
    "cbuffer C : register(b0) { float black, span, slope, start, power, middle, a, b; };\n"
    "float4 vs(uint i : SV_VertexID) : SV_Position { return float4(i == 1 ? 3 : -1, i == 2 ? -3 : 1, 0, 1); }\n"
    "#ifdef SLICE\n"
    "Texture2DArray<float4> t : register(t0);\n"
    "#define AT(p) t.Load(int4(int2(p), 0, 0))\n"
    "#else\n"
    "Texture2D<float4> t : register(t0);\n"
    "#define AT(p) t.Load(int3(int2(p), 0))\n"
    "#endif\n"
    "float4 luma(float4 p : SV_Position) : SV_Target {\n"
    "  float v = saturate(saturate((AT(p.xy).r - black) / span) * slope + start);\n"
    "  return black + span * (power == 1 ? v : pow(max(v, 1e-9), power) * (v > 0));\n"
    "}\n"
    "float4 chroma(float4 p : SV_Position) : SV_Target {\n"
    "  float2 c = AT(p.xy).rg - middle;\n"
    "  return float4(a * c.x - b * c.y + middle, b * c.x + a * c.y + middle, 0, 0);\n"
    "}\n";

static vlc_object_t *FindApp(vlc_object_t *obj)
{
    while (obj != NULL && var_Type(obj, "card-adjust") == 0) obj = obj->obj.parent;
    return obj;
}

static void Tell(filter_sys_t *sys, int state)
{
    if (sys->app) var_SetInteger(sys->app, "card-adjust", state);
}

static inline void Lock(filter_sys_t *sys) { if (sys->mutex) WaitForSingleObjectEx(sys->mutex, INFINITE, FALSE); }
static inline void Unlock(filter_sys_t *sys) { if (sys->mutex) ReleaseMutex(sys->mutex); }

#define DROP(p) do { if (p) { ((IUnknown *)(p))->lpVtbl->Release((IUnknown *)(p)); (p) = NULL; } } while (0)

static void Release(filter_sys_t *sys)
{
    sys->ready = false;
    DROP(sys->constants);
    for (int i = 0; i < 4; i++) DROP(sys->pixel[i / 2][i % 2]);
    DROP(sys->vertex);
    for (int i = 0; i < 2; i++) { DROP(sys->plane[i]); DROP(sys->copy_view[i]); }
    DROP(sys->target);
    DROP(sys->copy);
    DROP(sys->context);
    DROP(sys->device);
}

/* The two planes of an NV12 or P010 texture are seen as one and two channels. */
static DXGI_FORMAT PlaneFormat(DXGI_FORMAT texture, int plane)
{
    if (texture == DXGI_FORMAT_NV12) return plane ? DXGI_FORMAT_R8G8_UNORM : DXGI_FORMAT_R8_UNORM;
    return plane ? DXGI_FORMAT_R16G16_UNORM : DXGI_FORMAT_R16_UNORM;
}

static bool Can(ID3D11Device *device, DXGI_FORMAT format, UINT what)
{
    UINT support = 0;
    return SUCCEEDED(ID3D11Device_CheckFormatSupport(device, format, &support)) && (support & what) == what;
}

#define TRY(what, call) do { HRESULT hr = (call); if (FAILED(hr)) { msg_Warn(filter, "card-adjust: %s failed (0x%lX)", what, hr); return false; } } while (0)

static bool Compile(filter_t *filter, pD3DCompile compile, const char *entry, const char *target, bool slice, ID3DBlob **code)
{
    const D3D_SHADER_MACRO macros[] = { { slice ? "SLICE" : "WHOLE", "1" }, { NULL, NULL } };
    ID3DBlob *errors = NULL;
    HRESULT hr = compile(shader, sizeof(shader) - 1, NULL, macros, NULL, entry, target, 0, 0, code, &errors);
    if (FAILED(hr)) msg_Warn(filter, "card-adjust: shader %s (0x%lX): %s", entry, hr, errors ? (const char *)ID3D10Blob_GetBufferPointer(errors) : "");
    if (errors) ID3D10Blob_Release(errors);
    return SUCCEEDED(hr);
}

static bool Shaders(filter_t *filter, pD3DCompile compile)
{
    filter_sys_t *sys = filter->p_sys;
    ID3DBlob *code = NULL;
    if (!Compile(filter, compile, "vs", "vs_4_0", false, &code)) return false;
    HRESULT made = ID3D11Device_CreateVertexShader(sys->device, ID3D10Blob_GetBufferPointer(code), ID3D10Blob_GetBufferSize(code), NULL, &sys->vertex);
    ID3D10Blob_Release(code);
    TRY("vertex shader", made);
    for (int i = 0; i < 4; i++)
    {
        code = NULL;
        if (!Compile(filter, compile, i / 2 ? "chroma" : "luma", "ps_4_0", i % 2, &code)) return false;
        made = ID3D11Device_CreatePixelShader(sys->device, ID3D10Blob_GetBufferPointer(code), ID3D10Blob_GetBufferSize(code), NULL, &sys->pixel[i / 2][i % 2]);
        ID3D10Blob_Release(code);
        TRY("pixel shader", made);
    }
    return true;
}

static bool Prepare(filter_t *filter)
{
    filter_sys_t *sys = filter->p_sys;
    char test[12];
    if (GetEnvironmentVariableA("VLC_REDESIGN_ADJUST", test, sizeof(test)) - 1 < sizeof(test) - 1) /* test runs */
    {
        if (!strcmp(test, "fail")) return false;
        sys->no_picture = !strcmp(test, "nopicture");
        if (sys->no_picture || !strcmp(test, "later")) sys->later = 100;
    }
    /* A picture of the output tells which device, which size and which format. */
    picture_t *peek = filter_NewPicture(filter);
    if (peek == NULL) { msg_Warn(filter, "card-adjust: no output picture"); return false; }
    if (peek->p_sys != NULL && peek->p_sys->context != NULL && peek->p_sys->resource[0] != NULL)
    {
        sys->context = peek->p_sys->context;
        ID3D11DeviceContext_AddRef(sys->context);
        ID3D11DeviceContext_GetDevice(sys->context, &sys->device);
        ID3D11Texture2D_GetDesc((ID3D11Texture2D *)peek->p_sys->resource[0], &sys->desc);
    }
    picture_Release(peek);
    if (sys->device == NULL) { msg_Warn(filter, "card-adjust: no device"); return false; }

    HANDLE mutex = NULL;
    UINT size = sizeof(mutex);
    if (SUCCEEDED(ID3D11DeviceContext_GetPrivateData(sys->context, &GUID_CONTEXT_MUTEX, &size, &mutex)) && mutex != INVALID_HANDLE_VALUE)
        sys->mutex = mutex;

    DXGI_FORMAT format = sys->desc.Format;
    if (format != DXGI_FORMAT_NV12 && format != DXGI_FORMAT_P010) { msg_Warn(filter, "card-adjust: format %d", format); return false; }
    if (!Can(sys->device, format, D3D11_FORMAT_SUPPORT_TEXTURE2D | D3D11_FORMAT_SUPPORT_RENDER_TARGET)
        || !Can(sys->device, PlaneFormat(format, 0), D3D11_FORMAT_SUPPORT_RENDER_TARGET | D3D11_FORMAT_SUPPORT_SHADER_LOAD)
        || !Can(sys->device, PlaneFormat(format, 1), D3D11_FORMAT_SUPPORT_RENDER_TARGET | D3D11_FORMAT_SUPPORT_SHADER_LOAD))
    { msg_Warn(filter, "card-adjust: the card can't draw to format %d", format); return false; }

    D3D11_TEXTURE2D_DESC desc = { .Width = sys->desc.Width, .Height = sys->desc.Height, .MipLevels = 1, .ArraySize = 1,
        .Format = format, .SampleDesc.Count = 1, .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_RENDER_TARGET };
    TRY("texture", ID3D11Device_CreateTexture2D(sys->device, &desc, NULL, &sys->target));
    for (int i = 0; i < 2; i++)
    {
        D3D11_RENDER_TARGET_VIEW_DESC view = { .Format = PlaneFormat(format, i), .ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D };
        TRY("plane", ID3D11Device_CreateRenderTargetView(sys->device, (ID3D11Resource *)sys->target, &view, &sys->plane[i]));
    }
    D3D11_BUFFER_DESC buffer = { .ByteWidth = sizeof(struct constants), .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_CONSTANT_BUFFER };
    TRY("constants", ID3D11Device_CreateBuffer(sys->device, &buffer, NULL, &sys->constants));

    /* Part of Windows; libVLC's Direct3D 11 output needs it too. */
    HMODULE dll = LoadLibraryExW(L"d3dcompiler_47.dll", NULL, LOAD_LIBRARY_SEARCH_SYSTEM32);
    pD3DCompile compile = dll ? (pD3DCompile)(void *)GetProcAddress(dll, "D3DCompile") : NULL;
    bool ok = compile != NULL && Shaders(filter, compile);
    if (compile == NULL) msg_Warn(filter, "card-adjust: no shader compiler");
    if (dll) FreeLibrary(dll);
    return ok;
}

/* The views of the picture's two planes: its own, or those of a copy. */
static bool Source(filter_t *filter, const picture_sys_t *in, ID3D11ShaderResourceView *view[2], bool *slice)
{
    filter_sys_t *sys = filter->p_sys;
    if (in->resourceView[0] && in->resourceView[1])
    {
        D3D11_SHADER_RESOURCE_VIEW_DESC desc;
        ID3D11ShaderResourceView_GetDesc(in->resourceView[0], &desc);
        if (desc.Format == PlaneFormat(sys->desc.Format, 0) && (desc.ViewDimension == D3D11_SRV_DIMENSION_TEXTURE2D || desc.ViewDimension == D3D11_SRV_DIMENSION_TEXTURE2DARRAY))
        {
            view[0] = in->resourceView[0];
            view[1] = in->resourceView[1];
            *slice = desc.ViewDimension == D3D11_SRV_DIMENSION_TEXTURE2DARRAY;
            return true;
        }
    }
    D3D11_TEXTURE2D_DESC from;
    ID3D11Texture2D_GetDesc((ID3D11Texture2D *)in->resource[0], &from);
    if (from.Format != sys->desc.Format) { msg_Warn(filter, "card-adjust: picture of format %d", from.Format); return false; }
    if (sys->copy == NULL)
    {
        D3D11_TEXTURE2D_DESC desc = { .Width = from.Width, .Height = from.Height, .MipLevels = 1, .ArraySize = 1,
            .Format = from.Format, .SampleDesc.Count = 1, .Usage = D3D11_USAGE_DEFAULT, .BindFlags = D3D11_BIND_SHADER_RESOURCE };
        if (!Can(sys->device, from.Format, D3D11_FORMAT_SUPPORT_TEXTURE2D | D3D11_FORMAT_SUPPORT_SHADER_LOAD))
        { msg_Warn(filter, "card-adjust: a shader can't read format %d", from.Format); return false; }
        TRY("copy", ID3D11Device_CreateTexture2D(sys->device, &desc, NULL, &sys->copy));
        for (int i = 0; i < 2; i++)
        {
            D3D11_SHADER_RESOURCE_VIEW_DESC v = { .Format = PlaneFormat(from.Format, i), .ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D, .Texture2D.MipLevels = 1 };
            TRY("copy's plane", ID3D11Device_CreateShaderResourceView(sys->device, (ID3D11Resource *)sys->copy, &v, &sys->copy_view[i]));
        }
    }
    ID3D11DeviceContext_CopySubresourceRegion(sys->context, (ID3D11Resource *)sys->copy, 0, 0, 0, 0, in->resource[0], in->slice_index, NULL);
    view[0] = sys->copy_view[0];
    view[1] = sys->copy_view[1];
    *slice = false;
    return true;
}

static bool Neutral(const float v[VALUES])
{
    return v[CONTRAST] == 1 && v[BRIGHTNESS] == 1 && v[HUE] == 0 && v[SATURATION] == 1 && v[GAMMA] == 1;
}

/* A texture of 16 bits keeps 10-bit values in the upper ten. */
static struct constants Constants(const float v[VALUES], bool deep, bool full)
{
    const float one = deep ? 4 * 64 / 65535.f : 1 / 255.f, turn = v[HUE] * (float)(3.14159265358979 / 180);
    const float gamma = v[GAMMA] > 0 ? VLC_CLIP(v[GAMMA], .01f, 10.f) : 1;
    return (struct constants){ .black = full ? 0 : 16 * one, .span = full ? (deep ? 1023 * 64 / 65535.f : 1) : 219 * one,
        .slope = v[BRIGHTNESS] * v[CONTRAST], .start = .5f - .5f * v[CONTRAST], .power = 1 / gamma, .middle = 128 * one,
        .a = v[SATURATION] * cosf(turn), .b = v[SATURATION] * sinf(turn) };
}

/* The output draws with the same context and sets some of this only once, so all that is touched is put back. */
struct before
{
    ID3D11InputLayout *layout; D3D11_PRIMITIVE_TOPOLOGY topology;
    ID3D11VertexShader *vs; ID3D11PixelShader *ps; ID3D11GeometryShader *gs; ID3D11HullShader *hs; ID3D11DomainShader *ds;
    ID3D11ShaderResourceView *view; ID3D11Buffer *constants;
    ID3D11RasterizerState *raster; D3D11_VIEWPORT viewport[D3D11_VIEWPORT_AND_SCISSORRECT_OBJECT_COUNT_PER_PIPELINE]; UINT viewports;
    ID3D11RenderTargetView *target[D3D11_SIMULTANEOUS_RENDER_TARGET_COUNT]; ID3D11DepthStencilView *depth;
    ID3D11BlendState *blend; float factor[4]; UINT mask; ID3D11DepthStencilState *stencil; UINT reference;
};

static void Keep(ID3D11DeviceContext *c, struct before *s)
{
    memset(s, 0, sizeof(*s));
    ID3D11DeviceContext_IAGetInputLayout(c, &s->layout);
    ID3D11DeviceContext_IAGetPrimitiveTopology(c, &s->topology);
    ID3D11DeviceContext_VSGetShader(c, &s->vs, NULL, NULL);
    ID3D11DeviceContext_PSGetShader(c, &s->ps, NULL, NULL);
    ID3D11DeviceContext_GSGetShader(c, &s->gs, NULL, NULL);
    ID3D11DeviceContext_HSGetShader(c, &s->hs, NULL, NULL);
    ID3D11DeviceContext_DSGetShader(c, &s->ds, NULL, NULL);
    ID3D11DeviceContext_PSGetShaderResources(c, 0, 1, &s->view);
    ID3D11DeviceContext_PSGetConstantBuffers(c, 0, 1, &s->constants);
    ID3D11DeviceContext_RSGetState(c, &s->raster);
    s->viewports = ARRAY_SIZE(s->viewport);
    ID3D11DeviceContext_RSGetViewports(c, &s->viewports, s->viewport);
    ID3D11DeviceContext_OMGetRenderTargets(c, ARRAY_SIZE(s->target), s->target, &s->depth);
    ID3D11DeviceContext_OMGetBlendState(c, &s->blend, s->factor, &s->mask);
    ID3D11DeviceContext_OMGetDepthStencilState(c, &s->stencil, &s->reference);
}

static void PutBack(ID3D11DeviceContext *c, struct before *s)
{
    ID3D11DeviceContext_IASetInputLayout(c, s->layout);
    ID3D11DeviceContext_IASetPrimitiveTopology(c, s->topology);
    ID3D11DeviceContext_VSSetShader(c, s->vs, NULL, 0);
    ID3D11DeviceContext_PSSetShader(c, s->ps, NULL, 0);
    ID3D11DeviceContext_GSSetShader(c, s->gs, NULL, 0);
    ID3D11DeviceContext_HSSetShader(c, s->hs, NULL, 0);
    ID3D11DeviceContext_DSSetShader(c, s->ds, NULL, 0);
    ID3D11DeviceContext_PSSetShaderResources(c, 0, 1, &s->view);
    ID3D11DeviceContext_PSSetConstantBuffers(c, 0, 1, &s->constants);
    ID3D11DeviceContext_RSSetState(c, s->raster);
    ID3D11DeviceContext_RSSetViewports(c, s->viewports, s->viewport);
    ID3D11DeviceContext_OMSetRenderTargets(c, ARRAY_SIZE(s->target), s->target, s->depth);
    ID3D11DeviceContext_OMSetBlendState(c, s->blend, s->factor, s->mask);
    ID3D11DeviceContext_OMSetDepthStencilState(c, s->stencil, s->reference);
    DROP(s->layout); DROP(s->vs); DROP(s->ps); DROP(s->gs); DROP(s->hs); DROP(s->ds); DROP(s->view); DROP(s->constants); DROP(s->raster);
    for (unsigned i = 0; i < ARRAY_SIZE(s->target); i++) DROP(s->target[i]);
    DROP(s->depth); DROP(s->blend); DROP(s->stencil);
}

static void Draw(filter_sys_t *sys, ID3D11ShaderResourceView *view[2], bool slice, const struct constants *values)
{
    ID3D11DeviceContext *c = sys->context;
    struct before before;
    Keep(c, &before);
    ID3D11DeviceContext_UpdateSubresource(c, (ID3D11Resource *)sys->constants, 0, NULL, values, 0, 0);
    ID3D11DeviceContext_IASetInputLayout(c, NULL);
    ID3D11DeviceContext_IASetPrimitiveTopology(c, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ID3D11DeviceContext_VSSetShader(c, sys->vertex, NULL, 0);
    ID3D11DeviceContext_GSSetShader(c, NULL, NULL, 0);
    ID3D11DeviceContext_HSSetShader(c, NULL, NULL, 0);
    ID3D11DeviceContext_DSSetShader(c, NULL, NULL, 0);
    ID3D11DeviceContext_RSSetState(c, NULL);
    ID3D11DeviceContext_OMSetBlendState(c, NULL, NULL, 0xffffffff);
    ID3D11DeviceContext_OMSetDepthStencilState(c, NULL, 0);
    ID3D11DeviceContext_PSSetConstantBuffers(c, 0, 1, &sys->constants);
    for (int i = 0; i < 2; i++)
    {
        D3D11_VIEWPORT port = { 0, 0, (float)(sys->desc.Width >> i), (float)(sys->desc.Height >> i), 0, 1 };
        ID3D11DeviceContext_OMSetRenderTargets(c, 1, &sys->plane[i], NULL);
        ID3D11DeviceContext_RSSetViewports(c, 1, &port);
        ID3D11DeviceContext_PSSetShader(c, sys->pixel[i][slice], NULL, 0);
        ID3D11DeviceContext_PSSetShaderResources(c, 0, 1, &view[i]);
        ID3D11DeviceContext_Draw(c, 3, 0);
    }
    PutBack(c, &before);
}

static void GiveUp(filter_t *filter)
{
    Release(filter->p_sys);
    Tell(filter->p_sys, FAILED_);
}

static picture_t *Filter(filter_t *filter, picture_t *pic)
{
    filter_sys_t *sys = filter->p_sys;
    float v[VALUES];
    if (!sys->ready) return pic;
    for (int i = 0; i < VALUES; i++) v[i] = sys->app ? var_GetFloat(sys->app, own[i]) : var_GetFloat(filter, usual[i]);
    if (Neutral(v)) return pic;

    const picture_sys_t *in = pic->context ? &((struct va_pic_context *)pic->context)->picsys : pic->p_sys;
    if (in == NULL || in->resource[0] == NULL) return pic;
    bool stop = sys->later > 0 && --sys->later == 0;
    if (stop) sys->later = 1; /* and it stays that way */
    picture_t *out = stop && sys->no_picture ? NULL : filter_NewPicture(filter);
    if (out == NULL || out->p_sys == NULL)
    {
        if (out) picture_Release(out);
        /* One can be late, and is left out as in libVLC's filters. If none comes any more the film must not stand still. */
        if (++sys->missed >= 5)
        {
            msg_Warn(filter, "card-adjust: no output pictures");
            GiveUp(filter);
            return pic;
        }
        picture_Release(pic);
        return NULL;
    }
    sys->missed = 0;
    picture_CopyProperties(out, pic);

    struct constants values = Constants(v, sys->desc.Format == DXGI_FORMAT_P010, filter->fmt_in.video.b_color_range_full);
    ID3D11ShaderResourceView *view[2];
    bool slice;
    Lock(sys);
    bool ok = !stop && Source(filter, in, view, &slice);
    if (ok)
    {
        Draw(sys, view, slice, &values);
        ID3D11DeviceContext_CopySubresourceRegion(sys->context, out->p_sys->resource[0], out->p_sys->slice_index, 0, 0, 0, (ID3D11Resource *)sys->target, 0, NULL);
        HRESULT lost = ID3D11Device_GetDeviceRemovedReason(sys->device);
        if (FAILED(lost)) { msg_Warn(filter, "card-adjust: device lost (0x%lX)", lost); ok = false; }
    }
    Unlock(sys);
    if (!ok)
    {
        picture_Release(out);
        GiveUp(filter);
        return pic;
    }
    picture_Release(pic);
    return out;
}

static void Close(vlc_object_t *obj)
{
    filter_sys_t *sys = ((filter_t *)obj)->p_sys;
    Release(sys);
    free(sys);
}

static int Open(vlc_object_t *obj)
{
    filter_t *filter = (filter_t *)obj;
    vlc_fourcc_t chroma = filter->fmt_in.video.i_chroma;
    if (chroma != VLC_CODEC_D3D11_OPAQUE && chroma != VLC_CODEC_D3D11_OPAQUE_10B) return VLC_EGENERIC;
    if (!video_format_IsSimilar(&filter->fmt_in.video, &filter->fmt_out.video)) return VLC_EGENERIC;

    filter_sys_t *sys = calloc(1, sizeof(*sys));
    if (sys == NULL) return VLC_ENOMEM;
    sys->app = FindApp(obj);
    filter->p_sys = sys;
    filter->pf_video_filter = Filter;

    /* The options themselves are libVLC's own "adjust" filter's. */
    config_ChainParse(filter, "", usual, filter->p_cfg);
    for (int i = 0; i < VALUES; i++) var_CreateGetFloatCommand(filter, usual[i]);

    sys->ready = Prepare(filter);
    msg_Dbg(filter, "card-adjust: %s, %ux%u, format %d, full range %d", sys->ready ? "ready" : "can't work here",
        sys->desc.Width, sys->desc.Height, sys->desc.Format, filter->fmt_in.video.b_color_range_full);
    if (sys->ready) Tell(sys, WORKS);
    else GiveUp(filter);
    return VLC_SUCCESS;
}

vlc_module_begin()
    set_description("Picture settings for Direct3D 11 pictures")
    set_capability("video filter", 10)
    set_callbacks(Open, Close)
    add_shortcut("adjust")
vlc_module_end()
