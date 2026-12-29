#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <sys/mman.h>
extern "C" uint64_t f(const void*);
// tail <bytes behind a line> <0: the list ends inside mapped pages, 1: right in front of a page that is not there> <numbers>
int main(int c,char** v){ long off=atoi(v[1]), edge=atoi(v[2]), n=atoi(v[3]); char* m=(char*)mmap(0,1<<20,PROT_READ|PROT_WRITE,MAP_PRIVATE|MAP_ANONYMOUS,-1,0); munmap(m+(1<<19),1<<19); if (edge<2) for (long i=0;i<(1<<19);i++) m[i]=i*7;
 char* p= edge ? m+(1<<19)-n*8 : m+4096+off; if (edge==2) { p=m+65536; for (long i=0;i<n*8;i++) p[i]=i*7; } struct { uint64_t a,b; char* at; uint64_t len; uint32_t count; } s={0,0,p,(uint64_t)n,(uint32_t)n}; uint64_t t=0; for (int k=0;k<400000;k++) t+=f(&s); printf("%llu %ld",(unsigned long long)t,(long)p&63); }
