/* w_wad.c has a `strupr` of its own that returns nothing, and the library of Emscripten declares another. This gives
   that of the library another name. For w_wad.c alone: emcc -include. */
#define strupr strupr_of_the_library
#include <string.h>
#undef strupr
