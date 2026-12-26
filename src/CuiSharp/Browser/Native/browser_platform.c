#include <stddef.h>
#include <stdint.h>
#include <cui/cui.h>
#include "cui_internal.h"

/* Keep CUI's by-value struct on the C side. Mono's wasm reverse P/Invoke
 * cannot receive it; the browser host puts a scalar callback in platform.user. */
typedef void (*caret_callback)(float x, float y, float height);

static void text_input_rect(void *user, cui_rect caret)
{
    ((caret_callback)user)(caret.x, caret.y, caret.h);
}

uintptr_t cui_browser_caret_hook(void)
{
    return (uintptr_t)text_input_rect;
}

/* ---- touch scrolling ---------------------------------------------------
 * CUI's wheel entry point routes by pointer hover and smooths every whole
 * wheel line. A finger gesture needs the scroll area under the initial touch
 * locked for the whole drag, direct pixel movement with the finger, and a
 * boundary answer so inertia stops at an edge instead of waking frames.
 * The browser host passes the pointer to cui_draw_data, whose containing
 * cui_ctx is stable for the surface's lifetime. These helpers only read and
 * update the pinned CUI scroll state; native/CUI is never modified. */
static cui_ctx *browser_ctx(void *draw_data)
{
    return draw_data ? (cui_ctx *)((char *)draw_data - offsetof(cui_ctx, draw_data)) : NULL;
}

static cui_id browser_scroll_target(cui_ctx *ui, float x, float y, float dx, float dy)
{
    bool want_x = dx != 0 && fabsf(dx) >= fabsf(dy);
    bool want_y = dy != 0 && !want_x;
    if (!want_x && !want_y) return 0;
    bool fits = false, found_hot = false;
    cui_id target = 0;
    for (int i = ui->prev_hit_count - 1; i >= 0; i--) {
        cui_hit *h = &ui->prev_hits[i];
        if (!cui__rect_contains(h->rect, x, y)) continue;
        if ((h->flags & (CUI_NF_SCROLL_X | CUI_NF_SCROLL_Y)) && !fits) {
            cui_scroll_state *ss = cui_state(ui, h->id, sizeof *ss);
            bool can = (want_x && (h->flags & CUI_NF_SCROLL_X) && ss->content_w > ss->view_w + 0.5f) ||
                       (want_y && (h->flags & CUI_NF_SCROLL_Y) && ss->content_h > ss->view_h + 0.5f);
            if (can) target = h->id;
            fits = can;
        }
        if (!found_hot && (h->flags & (CUI_NF_INTERACTIVE | CUI_NF_BLOCKER | CUI_NF_HIT_OPAQUE))) found_hot = true;
        if (h->flags & CUI_NF_BLOCKER) break;
        if (found_hot && fits) break;
    }
    return target;
}

static float browser_bits_float(uint32_t bits)
{
    float v;
    memcpy(&v, &bits, sizeof v);
    return v;
}

/* Direction is the finger movement: positive dy drags content down (towards the start).
 * Coordinates cross as float bit patterns so .NET WebAssembly only needs the already
 * generated integer interp-to-native trampoline instead of a new float signature. */
int cui_browser_touch_scroll_begin(void *draw_data, uint32_t xbits, uint32_t ybits,
                                   uint32_t dxbits, uint32_t dybits)
{
    cui_ctx *ui = browser_ctx(draw_data);
    if (!ui || !ui->prev_hit_count) return 0;
    return (int)(uint32_t)browser_scroll_target(ui, browser_bits_float(xbits), browser_bits_float(ybits),
                                               browser_bits_float(dxbits), browser_bits_float(dybits));
}

/* Returns nonzero while the locked area can still move further in the delta's direction. */
int cui_browser_touch_scroll_move(void *draw_data, uint32_t id, uint32_t dxbits, uint32_t dybits)
{
    cui_ctx *ui = browser_ctx(draw_data);
    if (!ui || !id) return 0;
    float dx = browser_bits_float(dxbits), dy = browser_bits_float(dybits);
    cui_scroll_state *st = cui_state(ui, (cui_id)id, sizeof *st);
    if (!st || (st->view_w <= 0.5f && st->view_h <= 0.5f)) return 0;
    float max_y = CUI_MAX(0.0f, st->content_h - st->view_h);
    float max_x = CUI_MAX(0.0f, st->content_w - st->view_w);
    st->ty = cui__clampf(st->ty - dy, 0, max_y);
    st->tx = cui__clampf(st->tx - dx, 0, max_x);
    /* A finger drag tracks directly; the browser page's inertia supplies the decay. */
    st->y = st->ty;
    st->x = st->tx;
    st->last_activity = ui->time;
    cui_request_redraw(ui);
    if (fabsf(dy) >= fabsf(dx) && dy != 0) {
        return dy > 0 ? st->ty > 0.25f : st->ty < max_y - 0.25f;
    }
    if (dx != 0) {
        return dx > 0 ? st->tx > 0.25f : st->tx < max_x - 0.25f;
    }
    return 0;
}
