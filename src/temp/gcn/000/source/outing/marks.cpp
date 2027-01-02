/* How often each function of the original ran during the ticks, for a build with a call at the start of each. */
typedef unsigned long u32;
void say(const char* text);
void say_number(u32 n);
void say_hexadecimal(u32 w);
extern bool is_marking;
static struct Mark { u32 at, count; } marks[1 << 16];
extern "C" void __cyg_profile_func_enter(void* f, void*)
{
	if (!is_marking) return;
	u32 i = (u32)f * 2654435761u >> 16;
	while (marks[i].at && marks[i].at != (u32)f) i = (i + 1) & 0xFFFF;
	marks[i].at = (u32)f; marks[i].count++;
}
extern "C" void __cyg_profile_func_exit(void*, void*) { }
void say_marks() { for (u32 i = 0; i < 1 << 16; i++) if (marks[i].at) { say("mark "); say_hexadecimal(marks[i].at); say(" "); say_number(marks[i].count); say("\n"); } }
