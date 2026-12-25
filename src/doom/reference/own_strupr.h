// w_wad.c has a `strupr` of its own that returns nothing, and the library of Emscripten declares another. This one goes
// before that file and gives that of the library another name.
#define strupr strupr_of_the_library
#include <string.h>
#undef strupr
