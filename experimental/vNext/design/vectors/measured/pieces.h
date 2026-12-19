// The six pieces and what they are called with. Each form of pieces.c gives one table of them.
#include <stdint.h>
#include <stddef.h>
enum { WIDE = 258, HIGH = 130, BODIES = 256 };
typedef struct {
    const char *name;
    size_t (*line_end)(const uint8_t *text, size_t count, uint8_t stop);
    size_t (*padded)(const uint8_t *text, size_t count, uint8_t stop); // compare an explicit byte tail with a zero-padded load
    int (*unhex)(uint8_t *out, const uint8_t *text);                                    // 64 characters, 32 bytes
    size_t (*below)(uint32_t *out, size_t room, const uint32_t *list, size_t count, uint32_t limit); // SIZE_MAX for none
    size_t (*scratch)(uint32_t *out, const uint32_t *list, size_t count, uint32_t limit); // private scratch of count, prefix only
    void (*step)(uint8_t *now, const uint8_t *was);                                     // WIDE by HIGH, the edge is not written
    void (*move)(int64_t *x, int64_t *y, int64_t *vx, int64_t *vy);                     // BODIES, saturating
    void (*drag)(int64_t *x, int64_t *y, int64_t *vx, int64_t *vy);                     // the same, and v times 0.98
    void (*page)(const uint8_t *page, uint64_t out[2]);                                 // XXH3-128 of 4,096 bytes, low and high
} Form;
extern const uint8_t secret[192];
