/* A libVLC 3 video output for computers without a graphics card (or without a driver for it).
 *
 * There Windows imitates Direct3D on the processor, and libVLC's outputs cost far more than decoding the film: a 1080p60 video
 * took 7.4 cores to draw that way and 0.4 to decode (Ryzen 5 5600H, 2027-01-01). libVLC's plain "wingdi" output is much
 * cheaper, but converts at the film's full size first, shrinks with GDI's crudest method and ignores HDR.
 *
 * This one goes from the decoded picture to the size of the window in one pass: a 2x2 average as often as the film is twice
 * the window or more, then bilinear, then the colours, on a few threads. HDR10 and HLG get the same look as in our Direct3D
 * output (see LibVlcColour.targets). It draws straight into the window libVLC was given, without a window or thread of its own.
 * Turning and mirroring ("cpudraw-turn") is done on the way and costs next to nothing.
 *
 * Only used when asked for by name ("cpudraw"). Build: see build.ps1. LGPL-2.1-or-later. */
#define MODULE_STRING "cpudraw" /* here, because Windows PowerShell drops the quotes from an argument */
#include <winsock2.h>
int poll(struct pollfd *, unsigned, int); /* named by an inline function in vlc_threads.h, never called */

#include <vlc_common.h>
#include <vlc_plugin.h>
#include <vlc_picture_pool.h>
#include <vlc_vout_display.h>
#include <vlc_vout_window.h>
#include <windows.h>
#include <immintrin.h>
#include <math.h>

#define MAX_SLICES 6
#define AVX2 __attribute__((target("avx2")))

/* One plane of the film on its way to the window. */
struct plane
{
    const uint8_t *src;
    int pitch, bytes;      /* bytes of one sample: 1 or 2 */
    int shift;             /* to 15 bits */
    int halve;             /* 2x2 averages before the bilinear step */
    int w, h;              /* size after them */
    bool every_other;      /* colour lines are shared by two lines of the window */
    bool same;             /* as wide as in the window: nothing to stretch */
    int *ix; int16_t *fx;  /* per column of the window: left sample and its weights (pairs) */
    int *iy; int16_t *fy;
};

struct vout_display_sys_t
{
    vout_window_t *window;
    HWND hwnd;
    picture_pool_t *pool;
    vout_display_cfg_t cfg;
    HDC dc; HBITMAP bitmap; HGDIOBJ old; uint8_t *pixels;
    int client_w, client_h;
    RECT out;              /* where the picture is in the window, and the size of the bitmap */
    bool layout_dirty, borders, drawn;
    int turn;              /* quarter turns clockwise, +4 mirrored left to right, +8 upside down (before the turn) */
    int line_w, lines;     /* the picture before the turn: for a quarter turn a line becomes a column of the window */
    mtime_t last;
    picture_t *shown;      /* kept to draw again after a resize while paused */

    struct plane p[3];
    void *tables;
    int bits, sub_w, sub_h;
    bool swap_uv, avx2;
    /* colours, normal video: all in 1/8192, on 15 bit values */
    int16_t black, mid, luma, rv, gu, gv, bu;
    /* HDR */
    int hdr;               /* 0 no, 1 PQ, 2 HLG */
    bool wide;             /* BT.2020 primaries */
    float *linear; float *ootf; uint8_t *encode;

    int slices;            /* at most */
    float cost;            /* how long a picture takes on one thread, microseconds */
    PTP_WORK work[MAX_SLICES];
    struct slice { struct vout_display_sys_t *sys; int from, to; int16_t *buf; uint32_t *aside; } slice[MAX_SLICES];
    int buf_len;
    picture_t *pic;
};

/* ---- rows ---- */

/* Row j of a plane, averaged and as 15 bit numbers. */
static inline __attribute__((always_inline)) void load_row(const struct plane *p, int j, int16_t *restrict d, int16_t *restrict t)
{
    const int w = p->w, n = p->halve, s = p->shift;
    const uint8_t *r = p->src + ((ptrdiff_t)j << n) * p->pitch;
    if (n == 0)
    {
        if (p->bytes == 1) for (int x = 0; x < w; x++) d[x] = (int16_t)(r[x] << 7);
        else { const uint16_t *q = (const uint16_t *)r; for (int x = 0; x < w; x++) d[x] = (int16_t)(q[x] << s); }
    }
    else
    {
        /* 2^n rows of 2^n samples; the first step is pairs of rows, the rest works on its result */
        const int rows = 1 << n, full = w << (n - 1);
        for (int k = 0; k < rows; k += 2)
        {
            const uint8_t *a = r + k * (ptrdiff_t)p->pitch, *b = a + p->pitch;
            int16_t *o = k ? t : d;
            if (p->bytes == 1) for (int x = 0; x < full; x++) o[x] = (int16_t)((a[2 * x] + a[2 * x + 1] + b[2 * x] + b[2 * x + 1]) << 5);
            else
            {
                const uint16_t *c = (const uint16_t *)a, *e = (const uint16_t *)b;
                for (int x = 0; x < full; x++) o[x] = (int16_t)(((c[2 * x] + c[2 * x + 1] + e[2 * x] + e[2 * x + 1]) << s) >> 2);
            }
            if (k) for (int x = 0; x < full; x++) d[x] = (int16_t)(((int)d[x] * (k / 2) + t[x]) / (k / 2 + 1));
        }
        for (int m = full; m > w; m /= 2) for (int x = 0; x < m / 2; x++) d[x] = (int16_t)((d[2 * x] + d[2 * x + 1]) >> 1);
    }
    d[w] = d[w - 1];
}

static inline __attribute__((always_inline)) void mix_rows(const int16_t *restrict a, const int16_t *restrict b, int w0, int w1, int16_t *restrict d, int w)
{
    for (int x = 0; x < w; x++) d[x] = (int16_t)((a[x] * w0 + b[x] * w1) >> 14);
}

/* 8 bit rows that need no averaging go straight to the blend: 7 bits of weight make the 15 bit result fit as it is. */
static inline __attribute__((always_inline)) void mix_bytes(const uint8_t *restrict a, const uint8_t *restrict b, int w1, int16_t *restrict d, int w)
{
    const uint16_t f1 = (uint16_t)w1, f0 = (uint16_t)(128 - w1);
    for (int x = 0; x < w; x++) d[x] = (int16_t)(uint16_t)((uint16_t)(a[x] * f0) + (uint16_t)(b[x] * f1));
    d[w] = d[w - 1];
}
static void bytes_base(const uint8_t *a, const uint8_t *b, int w1, int16_t *d, int w) { mix_bytes(a, b, w1, d, w); }
AVX2 static void bytes_avx2(const uint8_t *a, const uint8_t *b, int w1, int16_t *d, int w) { mix_bytes(a, b, w1, d, w); }

static void load_row_base(const struct plane *p, int j, int16_t *d, int16_t *t) { load_row(p, j, d, t); }
AVX2 static void load_row_avx2(const struct plane *p, int j, int16_t *d, int16_t *t) { load_row(p, j, d, t); }
static void mix_base(const int16_t *a, const int16_t *b, int w0, int w1, int16_t *d, int w) { mix_rows(a, b, w0, w1, d, w); }
AVX2 static void mix_avx2(const int16_t *a, const int16_t *b, int w0, int w1, int16_t *d, int w) { mix_rows(a, b, w0, w1, d, w); }

static inline int32_t two(const int16_t *s) { int32_t v; memcpy(&v, s, 4); return v; }

static void stretch_base(const int16_t *s, const int *ix, const int16_t *fx, int16_t *d, int n)
{
    int x = 0;
    for (; x + 8 <= n; x += 8)
    {
        __m128i a = _mm_set_epi32(two(s + ix[x + 3]), two(s + ix[x + 2]), two(s + ix[x + 1]), two(s + ix[x]));
        __m128i b = _mm_set_epi32(two(s + ix[x + 7]), two(s + ix[x + 6]), two(s + ix[x + 5]), two(s + ix[x + 4]));
        a = _mm_srai_epi32(_mm_madd_epi16(a, _mm_loadu_si128((const __m128i *)(fx + 2 * x))), 14);
        b = _mm_srai_epi32(_mm_madd_epi16(b, _mm_loadu_si128((const __m128i *)(fx + 2 * x + 8))), 14);
        _mm_storeu_si128((__m128i *)(d + x), _mm_packs_epi32(a, b));
    }
    for (; x < n; x++) d[x] = (int16_t)((s[ix[x]] * fx[2 * x] + s[ix[x] + 1] * fx[2 * x + 1]) >> 14);
}

AVX2 static void stretch_avx2(const int16_t *s, const int *ix, const int16_t *fx, int16_t *d, int n)
{
    int x = 0;
    for (; x + 16 <= n; x += 16)
    {
        __m256i a = _mm256_i32gather_epi32((const int *)s, _mm256_loadu_si256((const __m256i *)(ix + x)), 2);
        __m256i b = _mm256_i32gather_epi32((const int *)s, _mm256_loadu_si256((const __m256i *)(ix + x + 8)), 2);
        a = _mm256_srai_epi32(_mm256_madd_epi16(a, _mm256_loadu_si256((const __m256i *)(fx + 2 * x))), 14);
        b = _mm256_srai_epi32(_mm256_madd_epi16(b, _mm256_loadu_si256((const __m256i *)(fx + 2 * x + 16))), 14);
        _mm256_storeu_si256((__m256i *)(d + x), _mm256_permute4x64_epi64(_mm256_packs_epi32(a, b), 0xd8));
    }
    for (; x < n; x++) d[x] = (int16_t)((s[ix[x]] * fx[2 * x] + s[ix[x] + 1] * fx[2 * x + 1]) >> 14);
}

/* ---- colours ---- */

static inline uint8_t clip8(int v) { return v < 0 ? 0 : v > 255 ? 255 : (uint8_t)v; }

static void sdr_tail(const vout_display_sys_t *s, const int16_t *y, const int16_t *u, const int16_t *v, uint8_t *d, int x, int n)
{
    for (; x < n; x++)
    {
        int l = ((y[x] - s->black) * s->luma >> 16) + 8, cu = u[x] - s->mid, cv = v[x] - s->mid;
        d[4 * x] = clip8((l + (cu * s->bu >> 16)) >> 4);
        d[4 * x + 1] = clip8((l + (cu * s->gu >> 16) + (cv * s->gv >> 16)) >> 4);
        d[4 * x + 2] = clip8((l + (cv * s->rv >> 16)) >> 4);
        d[4 * x + 3] = 255;
    }
}

/* mulhi of a 15 bit value and a factor in 1/8192 leaves 12 bits; the sum is rounded to 8 */
#define SDR(NAME, TARGET, V, STEP, LOAD, STORE, SET1, SUB, ADD, MUL, SRA, PACK, LO8, HI8, LO16, HI16, FIX) \
TARGET static void NAME(const vout_display_sys_t *s, const int16_t *y, const int16_t *u, const int16_t *v, uint8_t *d, int n) \
{ \
    const V black = SET1(s->black), mid = SET1(s->mid), luma = SET1(s->luma), rv = SET1(s->rv), gu = SET1(s->gu), gv = SET1(s->gv), \
        bu = SET1(s->bu), half = SET1(8), opaque = SET1(-1); \
    int x = 0; \
    for (; x + STEP <= n; x += STEP) \
    { \
        V l = ADD(MUL(SUB(LOAD((const V *)(y + x)), black), luma), half); \
        V cu = SUB(LOAD((const V *)(u + x)), mid), cv = SUB(LOAD((const V *)(v + x)), mid); \
        V r = SRA(ADD(l, MUL(cv, rv)), 4), b = SRA(ADD(l, MUL(cu, bu)), 4), g = SRA(ADD(ADD(l, MUL(cu, gu)), MUL(cv, gv)), 4); \
        V bg = LO8(PACK(b, b), PACK(g, g)), ra = LO8(PACK(r, r), opaque); \
        V p = LO16(bg, ra), q = HI16(bg, ra); \
        FIX \
    } \
    sdr_tail(s, y, u, v, d, x, n); \
}
SDR(sdr_base, , __m128i, 8, _mm_loadu_si128, _mm_storeu_si128, _mm_set1_epi16, _mm_sub_epi16, _mm_adds_epi16, _mm_mulhi_epi16, _mm_srai_epi16,
    _mm_packus_epi16, _mm_unpacklo_epi8, _mm_unpackhi_epi8, _mm_unpacklo_epi16, _mm_unpackhi_epi16,
    _mm_storeu_si128((__m128i *)(d + 4 * x), p); _mm_storeu_si128((__m128i *)(d + 4 * x + 16), q);)
SDR(sdr_avx2, AVX2, __m256i, 16, _mm256_loadu_si256, _mm256_storeu_si256, _mm256_set1_epi16, _mm256_sub_epi16, _mm256_adds_epi16, _mm256_mulhi_epi16,
    _mm256_srai_epi16, _mm256_packus_epi16, _mm256_unpacklo_epi8, _mm256_unpackhi_epi8, _mm256_unpacklo_epi16, _mm256_unpackhi_epi16,
    _mm256_storeu_si256((__m256i *)(d + 4 * x), _mm256_permute2x128_si256(p, q, 0x20)); _mm256_storeu_si256((__m256i *)(d + 4 * x + 32), _mm256_permute2x128_si256(p, q, 0x31));)

#define K .45f
#define W2 ((5.5f - K) / (1 - K) * (5.5f - K) / (1 - K))

/* Film light to screen, in units of white (203 nits): as hable() in LibVlcColour.targets. */
static void hdr_tail(const vout_display_sys_t *s, const int16_t *y, const int16_t *u, const int16_t *v, uint8_t *d, int x, int n)
{
    for (; x < n; x++)
    {
        int l = (y[x] - s->black) * s->luma >> 16, cu = u[x] - s->mid, cv = v[x] - s->mid;
        float r = s->linear[VLC_CLIP(l + (cv * s->rv >> 16), 0, 4095)];
        float g = s->linear[VLC_CLIP(l + (cu * s->gu >> 16) + (cv * s->gv >> 16), 0, 4095)];
        float b = s->linear[VLC_CLIP(l + (cu * s->bu >> 16), 0, 4095)];
        if (s->hdr == 2)
        {
            float k = s->ootf[(int)(sqrtf(__MIN(.2627f * r + .6780f * g + .0593f * b, 1.f)) * 4095)];
            r *= k; g *= k; b *= k;
        }
        if (s->wide)
        {
            float r2 = 1.6605f * r - .5876f * g - .0728f * b, g2 = -.1246f * r + 1.1329f * g - .0083f * b, b2 = -.0182f * r - .1006f * g + 1.1187f * b;
            r = r2; g = g2; b = b2;
        }
        float m = __MAX(__MAX(r, g), b), t = __MAX(m - K, 0) / (1 - K);
        float gain = (__MIN(m, K) + (1 - K) * t * (1 + t / W2) / (1 + t)) / __MAX(m, 1e-5f);
        d[4 * x] = s->encode[(int)(sqrtf(VLC_CLIP(b * gain, 0.f, 1.f)) * 4095)];
        d[4 * x + 1] = s->encode[(int)(sqrtf(VLC_CLIP(g * gain, 0.f, 1.f)) * 4095)];
        d[4 * x + 2] = s->encode[(int)(sqrtf(VLC_CLIP(r * gain, 0.f, 1.f)) * 4095)];
        d[4 * x + 3] = 255;
    }
}
static void hdr_base(const vout_display_sys_t *s, const int16_t *y, const int16_t *u, const int16_t *v, uint8_t *d, int n) { hdr_tail(s, y, u, v, d, 0, n); }

AVX2 static inline __m256 f8(const int16_t *p, int16_t less) { return _mm256_cvtepi32_ps(_mm256_sub_epi32(_mm256_cvtepi16_epi32(_mm_loadu_si128((const __m128i *)p)), _mm256_set1_epi32(less))); }
AVX2 static inline __m256 mul3(__m256 r, __m256 g, __m256 b, float a, float c, float e)
{
    return _mm256_add_ps(_mm256_add_ps(_mm256_mul_ps(r, _mm256_set1_ps(a)), _mm256_mul_ps(g, _mm256_set1_ps(c))), _mm256_mul_ps(b, _mm256_set1_ps(e)));
}
AVX2 static inline __m256 look(const float *t, __m256 v)
{
    __m256i i = _mm256_min_epi32(_mm256_max_epi32(_mm256_cvtps_epi32(v), _mm256_setzero_si256()), _mm256_set1_epi32(4095));
    return _mm256_i32gather_ps(t, i, 4);
}
AVX2 static inline __m256i code(const uint8_t *t, __m256 v)
{
    v = _mm256_min_ps(_mm256_max_ps(v, _mm256_setzero_ps()), _mm256_set1_ps(1));
    __m256i i = _mm256_cvttps_epi32(_mm256_mul_ps(_mm256_sqrt_ps(v), _mm256_set1_ps(4095)));
    return _mm256_and_si256(_mm256_i32gather_epi32((const int *)t, i, 1), _mm256_set1_epi32(255));
}
AVX2 static void hdr_avx2(const vout_display_sys_t *s, const int16_t *y, const int16_t *u, const int16_t *v, uint8_t *d, int n)
{
    const float q = 1 / 65536.f;
    const __m256 one = _mm256_set1_ps(1), k = _mm256_set1_ps(K), rest = _mm256_set1_ps(1 - K);
    int x = 0;
    for (; x + 8 <= n; x += 8)
    {
        __m256 l = _mm256_mul_ps(f8(y + x, s->black), _mm256_set1_ps(s->luma * q)), cu = f8(u + x, s->mid), cv = f8(v + x, s->mid);
        __m256 r = look(s->linear, _mm256_add_ps(l, _mm256_mul_ps(cv, _mm256_set1_ps(s->rv * q))));
        __m256 g = look(s->linear, _mm256_add_ps(l, _mm256_add_ps(_mm256_mul_ps(cu, _mm256_set1_ps(s->gu * q)), _mm256_mul_ps(cv, _mm256_set1_ps(s->gv * q)))));
        __m256 b = look(s->linear, _mm256_add_ps(l, _mm256_mul_ps(cu, _mm256_set1_ps(s->bu * q))));
        if (s->hdr == 2)
        {
            __m256 w = look(s->ootf, _mm256_mul_ps(_mm256_sqrt_ps(mul3(r, g, b, .2627f, .6780f, .0593f)), _mm256_set1_ps(4095)));
            r = _mm256_mul_ps(r, w); g = _mm256_mul_ps(g, w); b = _mm256_mul_ps(b, w);
        }
        if (s->wide)
        {
            __m256 r2 = mul3(r, g, b, 1.6605f, -.5876f, -.0728f), g2 = mul3(r, g, b, -.1246f, 1.1329f, -.0083f), b2 = mul3(r, g, b, -.0182f, -.1006f, 1.1187f);
            r = r2; g = g2; b = b2;
        }
        __m256 m = _mm256_max_ps(_mm256_max_ps(r, g), b), t = _mm256_div_ps(_mm256_max_ps(_mm256_sub_ps(m, k), _mm256_setzero_ps()), rest);
        __m256 top = _mm256_div_ps(_mm256_mul_ps(_mm256_mul_ps(rest, t), _mm256_add_ps(one, _mm256_mul_ps(t, _mm256_set1_ps(1 / W2)))), _mm256_add_ps(one, t));
        __m256 gain = _mm256_div_ps(_mm256_add_ps(_mm256_min_ps(m, k), top), _mm256_max_ps(m, _mm256_set1_ps(1e-5f)));
        __m256i o = _mm256_or_si256(code(s->encode, _mm256_mul_ps(b, gain)), _mm256_slli_epi32(code(s->encode, _mm256_mul_ps(g, gain)), 8));
        o = _mm256_or_si256(o, _mm256_or_si256(_mm256_slli_epi32(code(s->encode, _mm256_mul_ps(r, gain)), 16), _mm256_set1_epi32((int)0xff000000)));
        _mm256_storeu_si256((__m256i *)(d + 4 * x), o);
    }
    hdr_tail(s, y, u, v, d, x, n);
}

/* ---- one part of the window ---- */

/* Up to eight finished lines become columns. */
static void stand_up(const uint32_t *restrict src, int n, int len, uint32_t *restrict d, int pitch)
{
    int j = 0;
    for (; j + 4 <= n; j += 4)
    {
        const uint32_t *a = src + (ptrdiff_t)j * len;
        int x = 0;
        for (; x + 4 <= len; x += 4)
        {
            __m128i r0 = _mm_loadu_si128((const __m128i *)(a + x)), r1 = _mm_loadu_si128((const __m128i *)(a + len + x));
            __m128i r2 = _mm_loadu_si128((const __m128i *)(a + 2 * len + x)), r3 = _mm_loadu_si128((const __m128i *)(a + 3 * len + x));
            __m128i t0 = _mm_unpacklo_epi32(r0, r1), t1 = _mm_unpacklo_epi32(r2, r3), t2 = _mm_unpackhi_epi32(r0, r1), t3 = _mm_unpackhi_epi32(r2, r3);
            uint32_t *o = d + (ptrdiff_t)x * pitch + j;
            _mm_storeu_si128((__m128i *)o, _mm_unpacklo_epi64(t0, t1));
            _mm_storeu_si128((__m128i *)(o + pitch), _mm_unpackhi_epi64(t0, t1));
            _mm_storeu_si128((__m128i *)(o + 2 * (ptrdiff_t)pitch), _mm_unpacklo_epi64(t2, t3));
            _mm_storeu_si128((__m128i *)(o + 3 * (ptrdiff_t)pitch), _mm_unpackhi_epi64(t2, t3));
        }
        for (; x < len; x++) for (int k = 0; k < 4; k++) d[(ptrdiff_t)x * pitch + j + k] = a[k * len + x];
    }
    for (; j < n; j++) for (int x = 0; x < len; x++) d[(ptrdiff_t)x * pitch + j] = src[(ptrdiff_t)j * len + x];
}

static void run(struct slice *sl)
{
    vout_display_sys_t *s = sl->sys;
    const int width = s->line_w, len = s->buf_len;
    uint32_t *const pixels = (uint32_t *)s->pixels;
    int have[3][2] = { { -1, -1 }, { -1, -1 }, { -1, -1 } };
    int16_t *row[3][2], *tmp = sl->buf + 6 * len, *mixed = tmp + len, *line[3];
    for (int i = 0; i < 3; i++) { row[i][0] = sl->buf + 2 * i * len; row[i][1] = row[i][0] + len; line[i] = mixed + (i + 1) * len; }

    for (int y = sl->from; y < sl->to; y++)
    {
        for (int i = 0; i < 3; i++)
        {
            const struct plane *p = &s->p[i];
            /* a film has colour for every second line: every second line of the window is enough, unless it is enlarged */
            if (i && p->every_other && (y & 1) && y > sl->from) continue;
            const int a = p->iy[y], b = __MIN(a + 1, p->h - 1), w1 = p->fy[2 * y + 1];
            int16_t *out = mixed + (i + 1) * len;
            if (p->bytes == 1 && !p->halve)
            {
                const uint8_t *r = p->src + a * (ptrdiff_t)p->pitch;
                (s->avx2 ? bytes_avx2 : bytes_base)(r, b == a ? r : r + p->pitch, (w1 + 64) >> 7, p->same ? out : mixed, p->w);
                line[i] = out;
                if (!p->same) (s->avx2 ? stretch_avx2 : stretch_base)(mixed, p->ix, p->fx, out, width);
                continue;
            }
            if (have[i][0] != a && (have[i][1] == a || have[i][0] == b)) { int16_t *t = row[i][0]; row[i][0] = row[i][1]; row[i][1] = t; int h = have[i][0]; have[i][0] = have[i][1]; have[i][1] = h; }
            if (have[i][0] != a) { (s->avx2 ? load_row_avx2 : load_row_base)(p, a, row[i][0], tmp); have[i][0] = a; }
            const int16_t *src = row[i][0];
            if (w1 > 0 && b != a)
            {
                if (have[i][1] != b) { (s->avx2 ? load_row_avx2 : load_row_base)(p, b, row[i][1], tmp); have[i][1] = b; }
                (s->avx2 ? mix_avx2 : mix_base)(row[i][0], row[i][1], p->fy[2 * y], w1, mixed, p->w + 1);
                src = mixed;
            }
            line[i] = out;
            if (p->same) memcpy(out, src, width * 2);
            else (s->avx2 ? stretch_avx2 : stretch_base)(src, p->ix, p->fx, out, width);
        }
        const int held = (y - sl->from) & 7;
        uint8_t *d = (uint8_t *)(s->turn & 1 ? sl->aside + (ptrdiff_t)held * width : pixels + (ptrdiff_t)y * width);
        if (s->hdr) (s->avx2 ? hdr_avx2 : hdr_base)(s, line[0], line[1], line[2], d, width);
        else (s->avx2 ? sdr_avx2 : sdr_base)(s, line[0], line[1], line[2], d, width);
        if (s->turn & 1 && (held == 7 || y + 1 == sl->to)) stand_up(sl->aside, held + 1, width, pixels + y - held, s->lines);
    }
}
static void CALLBACK work(PTP_CALLBACK_INSTANCE i, void *p, PTP_WORK w) { (void)i; (void)w; run(p); }

/* ---- layout ---- */

static void axis(int n, int from, int whole, double src0, double src, int halve, int size, double site, bool mirror, int *ix, int16_t *fx)
{
    const double one = 1 << halve, step = src / whole / one;
    for (int x = 0; x < n; x++)
    {
        double c = src0 / one + ((mirror ? whole - 1 - (x + from) : x + from) + .5) * step - .5 + site / one;
        c = VLC_CLIP(c, 0., size - 1.);
        int i = (int)c, f = (int)((c - i) * 16384 + .5);
        if (i >= size - 1) { i = size - 1; f = 0; }
        ix[x] = i; fx[2 * x] = (int16_t)(16384 - f); fx[2 * x + 1] = (int16_t)f;
    }
}

static void free_layout(vout_display_sys_t *s)
{
    if (s->dc) { SelectObject(s->dc, s->old); DeleteObject(s->bitmap); DeleteDC(s->dc); }
    s->dc = NULL; s->bitmap = NULL; s->pixels = NULL;
    free(s->tables); s->tables = NULL;
    for (int i = 0; i < MAX_SLICES; i++) { _aligned_free(s->slice[i].buf); s->slice[i].buf = NULL; _aligned_free(s->slice[i].aside); s->slice[i].aside = NULL; }
}

static bool make_layout(vout_display_t *vd, const picture_t *pic)
{
    vout_display_sys_t *s = vd->sys;
    free_layout(s);
    s->layout_dirty = false; s->borders = true; s->drawn = false;
    vout_display_cfg_t cfg = s->cfg;
    cfg.display.width = s->client_w; cfg.display.height = s->client_h;
    vout_display_place_t place;
    /* libVLC turns a rotated film before it gets here; its format still describes it as it was */
    video_format_t film;
    video_format_ApplyRotation(&film, &vd->source);
    video_format_t seen = film;
    const bool sideways = s->turn & 1;
    if (sideways)
    {
        seen.i_visible_width = film.i_visible_height; seen.i_visible_height = film.i_visible_width;
        seen.i_width = film.i_height; seen.i_height = film.i_width;
        seen.i_sar_num = film.i_sar_den; seen.i_sar_den = film.i_sar_num;
    }
    vout_display_PlacePicture(&place, &seen, &cfg, false);
    RECT all = { 0, 0, s->client_w, s->client_h }, want = { place.x, place.y, place.x + (int)place.width, place.y + (int)place.height };
    if (!IntersectRect(&s->out, &all, &want)) { SetRectEmpty(&s->out); return false; }
    const int w = s->out.right - s->out.left, h = s->out.bottom - s->out.top;

    HDC screen = GetDC(s->hwnd);
    s->dc = CreateCompatibleDC(screen);
    BITMAPINFO bi = { .bmiHeader = { sizeof(BITMAPINFOHEADER), w, -h, 1, 32, BI_RGB } };
    s->bitmap = CreateDIBSection(screen, &bi, DIB_RGB_COLORS, (void **)&s->pixels, NULL, 0);
    ReleaseDC(s->hwnd, screen);
    if (!s->dc || !s->bitmap) { if (s->dc) DeleteDC(s->dc); s->dc = NULL; return false; }
    s->old = SelectObject(s->dc, s->bitmap);

    /* From here on along the film's own lines: where a line begins in the window and how long it is, and the same for its columns. */
    const int lw = s->line_w = sideways ? h : w, lh = s->lines = sideways ? w : h;
    const int pw = sideways ? place.height : place.width, ph = sideways ? place.width : place.height;
    const int from_x = sideways ? s->out.top - place.y : s->out.left - place.x, from_y = sideways ? s->out.left - place.x : s->out.top - place.y;
    const int quarter = s->turn & 3;
    const bool mirror_x = (quarter >= 2) != !!(s->turn & 4), mirror_y = (quarter == 1 || quarter == 2) != !!(s->turn & 8);

    s->tables = malloc(3 * (size_t)(w + h) * 8 + 64);
    if (!s->tables) return false;
    uint8_t *t = s->tables;
    s->buf_len = lw + 32;
    for (int i = 0; i < 3; i++)
    {
        struct plane *p = &s->p[i];
        const int sw = i ? s->sub_w : 0, sh = i ? s->sub_h : 0;
        const double x0 = film.i_x_offset / (double)(1 << sw), y0 = film.i_y_offset / (double)(1 << sh);
        const double vw = film.i_visible_width / (double)(1 << sw), vh = film.i_visible_height / (double)(1 << sh);
        /* up to the edge of the visible picture: what comes after it is not part of the film */
        const int fw = __MAX(1, __MIN((int)ceil(x0 + vw), pic->p[i].i_pitch / pic->p[i].i_pixel_pitch)), fh = __MAX(1, __MIN((int)ceil(y0 + vh), pic->p[i].i_lines));
        p->bytes = s->bits > 8 ? 2 : 1;
        p->shift = 15 - s->bits;
        p->halve = 0;
        while (p->halve < 4 && vw / pw / (1 << p->halve) >= 2 && vh / ph / (1 << p->halve) >= 2
            && (fw >> (p->halve + 1)) > 0 && (fh >> (p->halve + 1)) > 0) p->halve++;
        p->w = fw >> p->halve; p->h = fh >> p->halve;
        p->ix = (int *)t; t += lw * 4; p->fx = (int16_t *)t; t += lw * 4;
        p->iy = (int *)t; t += lh * 4; p->fy = (int16_t *)t; t += lh * 4;
        /* in most films a colour sits on the left of its two pixels */
        axis(lw, from_x, pw, x0, vw, p->halve, p->w, sw ? .25 : 0, mirror_x, p->ix, p->fx);
        p->every_other = i && sh && ph <= vh * 2.2;
        p->same = true;
        for (int x = 0; x < lw; x++) if (p->ix[x] != x || p->fx[2 * x + 1]) { p->same = false; break; }
        axis(lh, from_y, ph, y0, vh, p->halve, p->h, 0, mirror_y, p->iy, p->fy);
        s->buf_len = __MAX(s->buf_len, (p->w << __MAX(0, p->halve - 1)) + 32);
    }
    for (int i = 0; i < s->slices; i++)
        if (!(s->slice[i].buf = _aligned_malloc(11 * (size_t)s->buf_len * 2 + 64, 64)) || (sideways && !(s->slice[i].aside = _aligned_malloc((size_t)lw * 8 * 4, 64)))) return false;
    msg_Dbg(vd, "cpudraw: %dx%d at %d,%d, averaged %d times, turn %d, HDR %d, %d threads, AVX2 %d", w, h, (int)s->out.left, (int)s->out.top, s->p[0].halve, s->turn, s->hdr, s->slices, s->avx2);
    return true;
}

static void render(vout_display_t *vd, picture_t *pic)
{
    vout_display_sys_t *s = vd->sys;
    if ((s->layout_dirty || !s->tables) && !make_layout(vd, pic)) { free_layout(s); return; }
    for (int i = 0; i < 3; i++)
    {
        const plane_t *p = &pic->p[i && s->swap_uv ? 3 - i : i];
        s->p[i].src = p->p_pixels; s->p[i].pitch = p->i_pitch;
    }
    /* Handing work to other threads costs half as much again on a small picture (5.7 million cycles for 1080p on one thread,
     * 8.5 on six): only as many as it takes to be done in 4 ms. */
    const int h = s->lines, n = VLC_CLIP((int)ceilf(s->cost / 4000), 1, __MIN(s->slices, __MAX(1, h / 32)));
    const mtime_t begin = mdate();
    GdiFlush();
    for (int i = 0; i < n; i++) { s->slice[i].from = h * i / n; s->slice[i].to = h * (i + 1) / n; }
    for (int i = 1; i < n; i++) SubmitThreadpoolWork(s->work[i]);
    run(&s->slice[0]);
    for (int i = 1; i < n; i++) WaitForThreadpoolWorkCallbacks(s->work[i], FALSE);
    const float took = (float)(mdate() - begin) * n;
    s->cost += (took - s->cost) * (took < s->cost ? .05f : .2f);
    s->drawn = true;
}

static void blit(vout_display_sys_t *s, bool borders)
{
    HDC dc = GetDC(s->hwnd);
    if (!dc) return;
    if (s->drawn) BitBlt(dc, s->out.left, s->out.top, s->out.right - s->out.left, s->out.bottom - s->out.top, s->dc, 0, 0, SRCCOPY);
    if (borders || s->borders)
    {
        HBRUSH black = GetStockObject(BLACK_BRUSH);
        const RECT o = s->out, r[4] = { { 0, 0, s->client_w, o.top }, { 0, o.bottom, s->client_w, s->client_h }, { 0, o.top, o.left, o.bottom }, { o.right, o.top, s->client_w, o.bottom } };
        for (int i = 0; i < 4; i++) if (r[i].right > r[i].left && r[i].bottom > r[i].top) FillRect(dc, &r[i], black);
        s->borders = false;
    }
    ReleaseDC(s->hwnd, dc);
    GdiFlush();
    s->last = mdate();
}

/* ---- libVLC's side ---- */

static picture_pool_t *Pool(vout_display_t *vd, unsigned count)
{
    if (!vd->sys->pool) vd->sys->pool = picture_pool_NewFromFormat(&vd->fmt, count + 1);
    return vd->sys->pool;
}

static void Prepare(vout_display_t *vd, picture_t *pic, subpicture_t *sub) { (void)sub; render(vd, pic); }

static void Display(vout_display_t *vd, picture_t *pic, subpicture_t *sub)
{
    vout_display_sys_t *s = vd->sys;
    blit(s, false);
    if (s->shown) picture_Release(s->shown);
    s->shown = pic;
    if (sub) subpicture_Delete(sub);
}

static void Manage(vout_display_t *vd)
{
    vout_display_sys_t *s = vd->sys;
    RECT r;
    if (GetClientRect(s->hwnd, &r) && r.right > 0 && r.bottom > 0 && (r.right != s->client_w || r.bottom != s->client_h))
    {
        s->client_w = r.right; s->client_h = r.bottom;
        s->layout_dirty = true;
        vout_display_SendEventDisplaySize(vd, r.right, r.bottom);
    }
    const int turn = (int)var_InheritInteger(vd, "cpudraw-turn") & 15;
    if (turn != s->turn) { s->turn = turn; s->layout_dirty = true; }
    if (s->layout_dirty && s->shown) { render(vd, s->shown); blit(s, true); }
    /* Paused, or a film with few pictures: the window may have been covered or hidden in between. */
    else if (mdate() - s->last > 100000 && IsWindowVisible(s->hwnd)) blit(s, true);
}

static int Control(vout_display_t *vd, int query, va_list args)
{
    vout_display_sys_t *s = vd->sys;
    switch (query)
    {
        case VOUT_DISPLAY_CHANGE_DISPLAY_SIZE: case VOUT_DISPLAY_CHANGE_DISPLAY_FILLED: case VOUT_DISPLAY_CHANGE_ZOOM:
            s->cfg = *va_arg(args, const vout_display_cfg_t *);
            s->layout_dirty = true;
            return VLC_SUCCESS;
        case VOUT_DISPLAY_CHANGE_SOURCE_ASPECT: case VOUT_DISPLAY_CHANGE_SOURCE_CROP:
            s->layout_dirty = true;
            return VLC_SUCCESS;
        default:
            return VLC_EGENERIC;
    }
}

static bool make_hdr(vout_display_sys_t *s)
{
    s->linear = malloc(4096 * 4); s->ootf = malloc(4096 * 4); s->encode = malloc(4096 + 4);
    if (!s->linear || !s->ootf || !s->encode) return false;
    for (int i = 0; i < 4096; i++)
    {
        const double x = i / 4095.;
        if (s->hdr == 1)
        {
            const double p = pow(x, 1 / 78.84375);
            s->linear[i] = (float)(pow(__MAX(p - .8359375, 0) / (18.8515625 - 18.6875 * p), 1 / .1593017578125) * 10000 / 203);
        }
        else s->linear[i] = (float)((x <= .5 ? x * x / 3 : (exp((x - .55991073) / .17883277) + .28466892) / 12));
        s->ootf[i] = (float)(pow(x * x, .2) * 1000 / 203);   /* a 1000 nit screen, by the root of the light */
        s->encode[i] = (uint8_t)(pow(x * x, 1 / 2.2) * 255 + .5);
    }
    return true;
}

static void Close(vlc_object_t *obj)
{
    vout_display_t *vd = (vout_display_t *)obj;
    vout_display_sys_t *s = vd->sys;
    for (int i = 1; i < s->slices; i++) CloseThreadpoolWork(s->work[i]);
    if (s->shown) picture_Release(s->shown);
    if (s->pool) picture_pool_Release(s->pool);
    free_layout(s);
    free(s->linear); free(s->ootf); free(s->encode);
    if (s->window) vout_display_DeleteWindow(vd, s->window);
    free(s);
}

static int Open(vlc_object_t *obj)
{
    vout_display_t *vd = (vout_display_t *)obj;
    if (vd->source.projection_mode != PROJECTION_MODE_RECTANGULAR) return VLC_EGENERIC;
    vout_display_sys_t *s = vd->sys = calloc(1, sizeof(*s));
    if (!s) return VLC_ENOMEM;
    s->slices = 1;

    video_format_t fmt;
    video_format_ApplyRotation(&fmt, &vd->source);
    s->sub_w = s->sub_h = 1; s->bits = 8;
    bool full = vd->source.b_color_range_full;
    switch (fmt.i_chroma)
    {
        case VLC_CODEC_J420: full = true; break;
        case VLC_CODEC_I420: break;
        case VLC_CODEC_YV12: s->swap_uv = true; break;
        case VLC_CODEC_J422: full = true; s->sub_h = 0; break;
        case VLC_CODEC_I422: s->sub_h = 0; break;
        case VLC_CODEC_J444: full = true; s->sub_w = s->sub_h = 0; break;
        case VLC_CODEC_I444: s->sub_w = s->sub_h = 0; break;
        case VLC_CODEC_I420_10L: s->bits = 10; break;
        case VLC_CODEC_I422_10L: s->bits = 10; s->sub_h = 0; break;
        case VLC_CODEC_I444_10L: s->bits = 10; s->sub_w = s->sub_h = 0; break;
        case VLC_CODEC_I420_12L: s->bits = 12; break;
        case VLC_CODEC_I422_12L: s->bits = 12; s->sub_h = 0; break;
        case VLC_CODEC_I444_12L: s->bits = 12; s->sub_w = s->sub_h = 0; break;
        default:
            /* libVLC converts the rest, RGB always with the BT.601 numbers */
            if (!vlc_fourcc_IsYUV(fmt.i_chroma)) { fmt.space = COLOR_SPACE_BT601; full = false; }
            fmt.i_chroma = VLC_CODEC_I420;
            break;
    }

    s->window = vout_display_NewWindow(vd, VOUT_WINDOW_TYPE_HWND);
    if (!s->window) { Close(obj); return VLC_EGENERIC; }
    s->hwnd = s->window->handle.hwnd;
    RECT r;
    if (!GetClientRect(s->hwnd, &r)) SetRectEmpty(&r);
    s->client_w = __MAX(1, r.right); s->client_h = __MAX(1, r.bottom);
    s->cfg = *vd->cfg;
    s->turn = (int)var_InheritInteger(vd, "cpudraw-turn") & 15;

    float kr = .2126f, kb = .0722f;
    if (fmt.space == COLOR_SPACE_BT2020) { kr = .2627f; kb = .0593f; }
    else if (fmt.space == COLOR_SPACE_BT601 || (fmt.space == COLOR_SPACE_UNDEF && fmt.i_visible_height <= 576)) { kr = .299f; kb = .114f; }
    s->hdr = fmt.transfer == TRANSFER_FUNC_SMPTE_ST2084 ? 1 : fmt.transfer == TRANSFER_FUNC_ARIB_B67 ? 2 : 0;
    s->wide = fmt.primaries == COLOR_PRIMARIES_BT2020 || (s->hdr && fmt.primaries == COLOR_PRIMARIES_UNDEF);
    if (s->hdr && !make_hdr(s)) { Close(obj); return VLC_ENOMEM; }
    /* On 15 bits. mulhi by 8192 = divided by 8, which makes the whole range 4096 steps; HDR looks them up, SDR rounds to 256. */
    const float kg = 1 - kr - kb, one = 128, top = s->hdr ? 4095.f : 255 * 16.f;
    const float span = (full ? 255 : 219) * one, cspan = (full ? 255 : 224) * one, q = 65536 * top;
    s->black = full ? 0 : (int16_t)(16 * one); s->mid = (int16_t)(128 * one);
    s->luma = (int16_t)(q / span + .5f);
    s->rv = (int16_t)(2 * (1 - kr) * q / cspan + .5f); s->bu = (int16_t)(2 * (1 - kb) * q / cspan + .5f);
    s->gu = (int16_t)(-2 * (1 - kb) * kb / kg * q / cspan - .5f); s->gv = (int16_t)(-2 * (1 - kr) * kr / kg * q / cspan - .5f);

    s->cost = 8000;
    s->avx2 = IsProcessorFeaturePresent(PF_AVX2_INSTRUCTIONS_AVAILABLE) && !getenv("CPUDRAW_NO_AVX2");
    SYSTEM_INFO si;
    GetSystemInfo(&si);
    const char *forced = getenv("CPUDRAW_THREADS");   /* for measuring */
    const int want = VLC_CLIP(forced ? atoi(forced) : (int)si.dwNumberOfProcessors / 2, 1, MAX_SLICES);
    for (int i = 0; i < want; i++)
    {
        s->slice[i].sys = s;
        if (i && !(s->work[i] = CreateThreadpoolWork(work, &s->slice[i], NULL))) break;
        s->slices = i + 1;
    }

    vd->fmt = fmt;
    vd->info.is_slow = false;
    vd->info.has_double_click = false;
    vd->info.needs_hide_mouse = false;
    vd->info.has_pictures_invalid = false;
    vd->info.subpicture_chromas = NULL;
    vd->pool = Pool; vd->prepare = Prepare; vd->display = Display; vd->control = Control; vd->manage = Manage;
    vout_display_SendEventFullscreen(vd, false, false);
    vout_display_SendEventDisplaySize(vd, s->client_w, s->client_h);
    return VLC_SUCCESS;
}

vlc_module_begin()
    set_shortname("cpudraw")
    set_description("Video output for computers without a graphics card")
    set_category(CAT_VIDEO)
    set_subcategory(SUBCAT_VIDEO_VOUT)
    set_capability("vout display", 0)
    add_shortcut("cpudraw")
    add_integer("cpudraw-turn", 0, "Turn and mirror", "Quarter turns clockwise, +4 mirrored left to right, +8 upside down", true)
        change_volatile()
    set_callbacks(Open, Close)
vlc_module_end()
