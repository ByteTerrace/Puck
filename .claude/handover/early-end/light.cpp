#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
typedef uint64_t u64;
__attribute__((noinline)) u64 returns(const u64* of, u64 n, u64 bad) { u64 s=0; for (u64 i=0;i<n;i++) { if (of[i]==bad) return 0; s^=of[i]; } return s; }
__attribute__((noinline)) u64 breaks(const u64* of, u64 n, u64 bad) { u64 s=0; for (u64 i=0;i<n;i++) { if (of[i]==bad) break; s^=of[i]; } return s; }
int main(int c, char** v) { static u64 of[4096]; u64 x=1; for (auto& e: of) { x=x*6364136223846793005ull+1442695040888963407ull; e=x|1; }
  u64 t=0; for (int k=0;k<200000;k++) { asm volatile("":::"memory"); t+= v[1][0]=='r' ? returns(of,4096,0) : breaks(of,4096,0); } printf("%llu\n",(unsigned long long)t); }
