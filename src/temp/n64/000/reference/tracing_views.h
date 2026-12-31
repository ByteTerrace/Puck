/* What the camera of the original sees of the ground in each fifth picture, and what light is on it. */
extern Out *stock_views; __attribute__((weak)) Out *stock_views;
extern __SIZE_TYPE__ fwrite(const void *, __SIZE_TYPE__, __SIZE_TYPE__, Out *);
static uint32_t view_words[1 << 16]; static int view_used;
static void view_put(uint32_t w) { if (view_used < (1 << 16)) view_words[view_used++] = w; }
static void view_float(f32 x) { uint32_t w; memcpy(&w, &x, 4); view_put(w); }
static void view_floats(const f32 *v, int n) { while (n-- > 0) view_float(*v++); }
static int view_begin(int kind) {
    if (getenv("RS_VIEWS") == NULL) return 0;
    if (stock_views == NULL) stock_views = fopen(getenv("RS_VIEWS"), "w");
    view_used = 1; view_put(kind); return 1;
}
static void view_end(void) { view_words[0] = view_used; fwrite(view_words, 4, view_used, stock_views); fflush(stock_views); }

/* The models that the original draws in a picture: noted by Model_Draw, and written with the ground of the picture. */
struct ViewedModel { uint32_t name, how, digest; f32 frame[12], at[3], radius; };
extern struct ViewedModel viewed_models[512]; __attribute__((weak)) struct ViewedModel viewed_models[512];
extern int viewed_count; __attribute__((weak)) int viewed_count;
extern f32 viewed_wide; __attribute__((weak)) f32 viewed_wide;
