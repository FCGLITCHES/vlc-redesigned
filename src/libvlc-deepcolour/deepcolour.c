/* A libVLC 3 video converter for what its Direct3D 11 output can't draw itself: 4:2:2, 4:4:4 and 12-bit video with more
 * than 8 bits (camera .mov files, ProRes, H.264 High 4:2:2) to 16-bit RGBA, which it can. And 8-bit 4:2:2 and 4:4:4
 * (screen recordings, MJPEG) to planar YUVA, where swscale managed 20 to 32 pictures a second at 4K.
 *
 * libVLC hands these to swscale, which took 130 ms for a 1080p picture on one core: 7 of 60 pictures a second were shown.
 * It also always used the BT.601 matrix. This one works on several cores with AVX2, keeps every bit, and uses the matrix
 * and range the file names.
 *
 * Build: see build.ps1. LGPL-2.1-or-later, like the rest of the project and libVLC. */
#define MODULE_STRING "deepcolour" /* here, because Windows PowerShell drops the quotes from an argument */
#include <winsock2.h>
int poll(struct pollfd *, unsigned, int); /* named by an inline function in vlc_threads.h, never called */

#include <vlc_common.h>
#include <vlc_plugin.h>
#include <vlc_filter.h>
#include <vlc_picture.h>
#include <windows.h>
#include <immintrin.h>

#define MAX_SLICES 8
#define MIN_LINES 64

struct slice { const struct frame *f; int from, to; };
enum way { RGB_C, RGB_AVX2, PLANAR };

struct frame
{
    const uint8_t *src[3];
    int pitch[3];
    uint8_t *dst[4];
    int dst_pitch[4], width, sub_w, sub_h, last_c_row;
    /* rgb = y * luma + offset + chroma, all on the 0..65535 scale of the output */
    float luma, offset[3], rv, gu, gv, bu;
};

struct filter_sys_t
{
    PTP_WORK work[MAX_SLICES];
    struct slice slice[MAX_SLICES];
    int slices, bits, sub_w, sub_h;
    enum way way;
};

static inline uint16_t clip(float v) { return v <= 0 ? 0 : v >= 65535 ? 65535 : (uint16_t)(v + .5f); }

/* The colour of pixel x: 4:2:2 and 4:2:0 have one on every other pixel, in between is the average of both neighbours. */
static inline int chroma(const uint16_t *c, int x, int width, int sub)
{
    if (!sub) return c[x];
    int i = x >> 1, last = (width - 1) >> 1;
    return x & 1 ? (c[i] + c[i < last ? i + 1 : last] + 1) >> 1 : c[i];
}

static void line_c(const struct frame *f, const uint16_t *y, const uint16_t *u, const uint16_t *v, uint16_t *d, int x)
{
    for (; x < f->width; x++)
    {
        float l = y[x] * f->luma, cu = chroma(u, x, f->width, f->sub_w), cv = chroma(v, x, f->width, f->sub_w);
        d[4 * x] = clip(l + f->offset[0] + cv * f->rv);
        d[4 * x + 1] = clip(l + f->offset[1] + cu * f->gu + cv * f->gv);
        d[4 * x + 2] = clip(l + f->offset[2] + cu * f->bu);
        d[4 * x + 3] = 65535;
    }
}

__attribute__((target("avx2")))
static inline __m256 wide(const uint16_t *c, int x, int sub)
{
    __m128i s;
    if (sub)
    {
        __m128i a = _mm_loadl_epi64((const __m128i *)(c + (x >> 1))), b = _mm_loadl_epi64((const __m128i *)(c + (x >> 1) + 1));
        s = _mm_unpacklo_epi16(a, _mm_avg_epu16(a, b));
    }
    else s = _mm_loadu_si128((const __m128i *)(c + x));
    return _mm256_cvtepi32_ps(_mm256_cvtepu16_epi32(s));
}

__attribute__((target("avx2")))
static inline __m128i narrow(__m256 v)
{
    __m256i i = _mm256_cvtps_epi32(v);
    return _mm_packus_epi32(_mm256_castsi256_si128(i), _mm256_extracti128_si256(i, 1));
}

__attribute__((target("avx2")))
static void line_avx2(const struct frame *f, const uint16_t *y, const uint16_t *u, const uint16_t *v, uint16_t *d)
{
    const __m256 luma = _mm256_set1_ps(f->luma), rv = _mm256_set1_ps(f->rv), gu = _mm256_set1_ps(f->gu),
        gv = _mm256_set1_ps(f->gv), bu = _mm256_set1_ps(f->bu), o0 = _mm256_set1_ps(f->offset[0]),
        o1 = _mm256_set1_ps(f->offset[1]), o2 = _mm256_set1_ps(f->offset[2]);
    const __m128i opaque = _mm_set1_epi16(-1);
    int x = 0;
    /* The last pixels go one by one: the average looks one colour ahead. */
    for (; x + 16 <= f->width; x += 8)
    {
        __m256 l = _mm256_mul_ps(_mm256_cvtepi32_ps(_mm256_cvtepu16_epi32(_mm_loadu_si128((const __m128i *)(y + x)))), luma);
        __m256 cu = wide(u, x, f->sub_w), cv = wide(v, x, f->sub_w);
        __m128i r = narrow(_mm256_add_ps(_mm256_add_ps(_mm256_mul_ps(cv, rv), l), o0));
        __m128i g = narrow(_mm256_add_ps(_mm256_add_ps(_mm256_mul_ps(cu, gu), _mm256_mul_ps(cv, gv)), _mm256_add_ps(l, o1)));
        __m128i b = narrow(_mm256_add_ps(_mm256_add_ps(_mm256_mul_ps(cu, bu), l), o2));
        __m128i rg = _mm_unpacklo_epi16(r, g), rg2 = _mm_unpackhi_epi16(r, g);
        __m128i ba = _mm_unpacklo_epi16(b, opaque), ba2 = _mm_unpackhi_epi16(b, opaque);
        __m128i *o = (__m128i *)(d + 4 * x);
        _mm_storeu_si128(o, _mm_unpacklo_epi32(rg, ba));
        _mm_storeu_si128(o + 1, _mm_unpackhi_epi32(rg, ba));
        _mm_storeu_si128(o + 2, _mm_unpacklo_epi32(rg2, ba2));
        _mm_storeu_si128(o + 3, _mm_unpackhi_epi32(rg2, ba2));
    }
    line_c(f, y, u, v, d, x);
}

/* 8 bits: 4:2:2 gets a colour for every pixel, the average of both neighbours on the odd ones. SSE2 is always there. */
static void widen(uint8_t *d, const uint8_t *c, int width)
{
    int x = 0, last = (width - 1) >> 1;
    for (; x + 34 <= width; x += 32)
    {
        __m128i a = _mm_loadu_si128((const __m128i *)(c + (x >> 1))), m = _mm_avg_epu8(a, _mm_loadu_si128((const __m128i *)(c + (x >> 1) + 1)));
        _mm_storeu_si128((__m128i *)(d + x), _mm_unpacklo_epi8(a, m));
        _mm_storeu_si128((__m128i *)(d + x + 16), _mm_unpackhi_epi8(a, m));
    }
    for (; x < width; x++)
    {
        int i = x >> 1;
        d[x] = x & 1 ? (c[i] + c[i < last ? i + 1 : last] + 1) >> 1 : c[i];
    }
}

static void run_planes(const struct slice *s)
{
    const struct frame *f = s->f;
    for (int row = s->from; row < s->to; row++)
    {
        memcpy(f->dst[0] + row * (ptrdiff_t)f->dst_pitch[0], f->src[0] + row * (ptrdiff_t)f->pitch[0], f->width);
        for (int p = 1; p < 3; p++)
        {
            uint8_t *d = f->dst[p] + row * (ptrdiff_t)f->dst_pitch[p];
            const uint8_t *c = f->src[p] + row * (ptrdiff_t)f->pitch[p];
            if (f->sub_w) widen(d, c, f->width);
            else memcpy(d, c, f->width);
        }
        memset(f->dst[3] + row * (ptrdiff_t)f->dst_pitch[3], 255, f->width);
    }
}

static void run_slice(const struct slice *s, enum way way)
{
    if (way == PLANAR) { run_planes(s); return; }
    const struct frame *f = s->f;
    for (int row = s->from; row < s->to; row++)
    {
        int c = __MIN(row >> f->sub_h, f->last_c_row);
        const uint16_t *y = (const uint16_t *)(f->src[0] + row * (ptrdiff_t)f->pitch[0]);
        const uint16_t *u = (const uint16_t *)(f->src[1] + c * (ptrdiff_t)f->pitch[1]);
        const uint16_t *v = (const uint16_t *)(f->src[2] + c * (ptrdiff_t)f->pitch[2]);
        uint16_t *d = (uint16_t *)(f->dst[0] + row * (ptrdiff_t)f->dst_pitch[0]);
        if (way == RGB_AVX2) line_avx2(f, y, u, v, d);
        else line_c(f, y, u, v, d, 0);
    }
}

static void CALLBACK work_avx2(PTP_CALLBACK_INSTANCE i, void *p, PTP_WORK w) { (void)i; (void)w; run_slice(p, RGB_AVX2); }
static void CALLBACK work_c(PTP_CALLBACK_INSTANCE i, void *p, PTP_WORK w) { (void)i; (void)w; run_slice(p, RGB_C); }
static void CALLBACK work_planes(PTP_CALLBACK_INSTANCE i, void *p, PTP_WORK w) { (void)i; (void)w; run_slice(p, PLANAR); }

static picture_t *Convert(filter_t *filter, picture_t *in)
{
    filter_sys_t *sys = filter->p_sys;
    picture_t *out = filter_NewPicture(filter);
    if (out == NULL) { picture_Release(in); return NULL; }

    const video_format_t *fmt = &filter->fmt_in.video;
    int width = __MIN(fmt->i_x_offset + fmt->i_visible_width, (unsigned)out->p[0].i_pitch / out->p[0].i_pixel_pitch);
    int height = __MIN(fmt->i_y_offset + fmt->i_visible_height, (unsigned)out->p[0].i_lines);
    height = __MIN(height, in->p[0].i_lines);
    width = __MIN(width, in->p[0].i_pitch / (sys->way == PLANAR ? 1 : 2));

    float kr = .2126f, kb = .0722f;
    if (fmt->space == COLOR_SPACE_BT2020) { kr = .2627f; kb = .0593f; }
    else if (fmt->space == COLOR_SPACE_BT601 || (fmt->space == COLOR_SPACE_UNDEF && fmt->i_visible_height <= 576)) { kr = .299f; kb = .114f; }
    const float kg = 1 - kr - kb, one = (float)(1 << (sys->bits - 8)), top = (float)((1 << sys->bits) - 1);
    const bool full = fmt->b_color_range_full;
    const float black = full ? 0 : 16 * one, luma = 65535 / (full ? top : 219 * one), col = 65535 / (full ? top : 224 * one);
    const float mid = 128 * one;

    struct frame f = {
        .src = { in->p[0].p_pixels, in->p[1].p_pixels, in->p[2].p_pixels },
        .pitch = { in->p[0].i_pitch, in->p[1].i_pitch, in->p[2].i_pitch },
        .width = width,
        .sub_w = sys->sub_w, .sub_h = sys->sub_h, .last_c_row = in->p[1].i_lines - 1,
        .luma = luma, .rv = 2 * (1 - kr) * col, .bu = 2 * (1 - kb) * col,
        .gu = -2 * (1 - kb) * kb / kg * col, .gv = -2 * (1 - kr) * kr / kg * col,
    };
    for (int i = 0; i < out->i_planes && i < 4; i++)
    {
        f.dst[i] = out->p[i].p_pixels;
        f.dst_pitch[i] = out->p[i].i_pitch;
    }
    f.offset[0] = -black * luma - mid * f.rv;
    f.offset[1] = -black * luma - mid * (f.gu + f.gv);
    f.offset[2] = -black * luma - mid * f.bu;

    int n = __MAX(1, __MIN(sys->slices, height / MIN_LINES));
    for (int i = 0; i < n; i++)
        sys->slice[i] = (struct slice){ &f, (int)((int64_t)height * i / n), (int)((int64_t)height * (i + 1) / n) };
    for (int i = 1; i < n; i++) SubmitThreadpoolWork(sys->work[i]);
    run_slice(&sys->slice[0], sys->way);
    for (int i = 1; i < n; i++) WaitForThreadpoolWorkCallbacks(sys->work[i], FALSE);

    picture_CopyProperties(out, in);
    picture_Release(in);
    return out;
}

static void Close(vlc_object_t *obj)
{
    filter_sys_t *sys = ((filter_t *)obj)->p_sys;
    for (int i = 1; i < sys->slices; i++) CloseThreadpoolWork(sys->work[i]);
    free(sys);
}

static int Open(vlc_object_t *obj)
{
    filter_t *filter = (filter_t *)obj;
    const video_format_t *in = &filter->fmt_in.video, *out = &filter->fmt_out.video;
    if (in->i_width != out->i_width || in->i_height != out->i_height
        || in->orientation != out->orientation)
        return VLC_EGENERIC;

    int bits, sub_w = 0, sub_h = 0;
    switch (in->i_chroma)
    {
        case VLC_CODEC_I420_12L: bits = 12; sub_w = sub_h = 1; break;
        case VLC_CODEC_I422_10L: bits = 10; sub_w = 1; break;
        case VLC_CODEC_I422_12L: bits = 12; sub_w = 1; break;
        case VLC_CODEC_I444_10L: case VLC_CODEC_YUVA_444_10L: bits = 10; break;
        case VLC_CODEC_I444_12L: case VLC_CODEC_YUVA_444_12L: bits = 12; break;
        case VLC_CODEC_I422: case VLC_CODEC_J422: bits = 8; sub_w = 1; break;
        case VLC_CODEC_I444: case VLC_CODEC_J444: bits = 8; break;
        default: return VLC_EGENERIC;
    }
    if (out->i_chroma != (bits == 8 ? VLC_CODEC_YUVA : VLC_CODEC_RGBA64)) return VLC_EGENERIC;

    filter_sys_t *sys = calloc(1, sizeof(*sys));
    if (sys == NULL) return VLC_ENOMEM;
    sys->bits = bits;
    sys->sub_w = sub_w;
    sys->sub_h = sub_h;
    sys->way = bits == 8 ? PLANAR : IsProcessorFeaturePresent(PF_AVX2_INSTRUCTIONS_AVAILABLE) ? RGB_AVX2 : RGB_C;
    SYSTEM_INFO si;
    GetSystemInfo(&si);
    /* Half the processor at most: the same picture also has to be decoded. */
    int want = VLC_CLIP((int)si.dwNumberOfProcessors / 2, 1, MAX_SLICES);
    sys->slices = 1;
    for (int i = 1; i < want; i++)
    {
        sys->work[i] = CreateThreadpoolWork(sys->way == PLANAR ? work_planes : sys->way == RGB_AVX2 ? work_avx2 : work_c, &sys->slice[i], NULL);
        if (sys->work[i] == NULL) break;
        sys->slices = i + 1;
    }
    filter->p_sys = sys;
    filter->pf_video_filter = Convert;
    msg_Dbg(filter, "deepcolour: %4.4s, %d bits, %d slices, way %d, space %d, full range %d",
        (const char *)&in->i_chroma, bits, sys->slices, sys->way, in->space, in->b_color_range_full);
    return VLC_SUCCESS;
}

vlc_module_begin()
    set_description("Fast 4:2:2 and 4:4:4 for the Direct3D 11 output")
    set_capability("video converter", 200)
    set_callbacks(Open, Close)
vlc_module_end()
