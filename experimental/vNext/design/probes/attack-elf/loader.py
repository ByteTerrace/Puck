"""Extend this design's ELF fixture with a new entry point. No libc startup wrapper.
Run with Python 3 from probes/ in WSL, then execute attack-elf/obj/loader.
The ELF is the test. Python only writes the bytes, no compiler or linker needed.
"""
import hashlib
from pathlib import Path
from struct import pack, pack_into

image = bytearray(Path('native-image/out/hello.elf').read_bytes())
assert hashlib.sha256(image).hexdigest() == 'd329f422c19aef0eaaf357025129f62d2522905dc5afef3e6322010e2f89c8ba'
# Preserve emitted PT_INTERP, dynamic tables, RW segment and GLOB_DAT locations.
labels = dict(write=0x2100, exit=0x2108, dlopen=0x2110, dlsym=0x2118)
code = bytearray()
fixups = []

def data(name, content):
    image.extend(bytes(-len(image) % 8))
    labels[name] = len(image)
    image.extend(content)

def op(hex_bytes, target=None):
    code.extend(bytes.fromhex(hex_bytes))
    if target:
        fixups.append((len(code), target))
        code.extend(bytes(4))

def check(condition='0f85'):   # eax must be zero, or rax must be non-null
    op('85c0' if condition == '0f85' else '4885c0')
    op(condition, 'bad')

def library(soname, symbols):
    data(soname, soname.encode()+b'\0')
    op('488d3d', soname)       # rdi = name
    op('be02000000')           # esi = RTLD_NOW
    op('ff15', 'dlopen')
    check('0f84')
    op('4989c4')               # r12 = handle
    for symbol in symbols:
        data(symbol+'_name', symbol.encode()+b'\0')
        data(symbol, bytes(8))
        op('4c89e7')           # rdi = r12
        op('488d35', symbol+'_name')
        op('ff15', 'dlsym')
        check('0f84')
        op('488905', symbol)

library('libxcb.so.1', ['xcb_connect'])
library('libc.so.6', ['pthread_create', 'pthread_join'])
library('libvulkan.so.1', ['vkCreateInstance', 'vkEnumeratePhysicalDevices', 'vkDestroyInstance'])
data('ci', pack('<I', 1) + bytes(60))   # VkInstanceCreateInfo, default API 1.0
for name in ['instance','n','thread','ctx']:
    data(name, bytes(8))
op('488d3d','ci')
op('31f6')
op('488d15','instance')
op('ff15','vkCreateInstance')
check()
op('488b3d','instance')
op('488d35','n')
op('31d2')
op('ff15','vkEnumeratePhysicalDevices')
check()
op('8b05','n')
op('85c0')
op('0f84','bad')
op('488d3d','thread')  # pthread_create takes the address of the output pthread_t
op('31f6')
op('488d15','worker')
op('488d0d','ctx')
op('ff15','pthread_create')
check()
op('488b3d','thread')
op('31f6')
op('ff15','pthread_join')
check()
op('488b3d','instance')
op('31f6')
op('ff15','vkDestroyInstance')
# stdout: three u32 values (device count, rsp%16, MXCSR).
for name, size in [('n',4), ('ctx',8)]:
    op('bf01000000')
    op('488d35',name)
    op('ba'+pack('<I',size).hex())
    op('ff15','write')
op('31ff')
op('ff15','exit')
labels['bad'] = 0x1000+len(code)
op('bf01000000')
op('ff15','exit')
labels['worker'] = 0x1000+len(code)
# SysV pthread entry. Store rsp alignment and MXCSR through explicit context.
op('4889e0 83e00f 8907 0fae5f04 31c0 c3')
for off, target in fixups:
    pack_into('<i',code,off,labels[target]-(0x1000+off+4))
assert len(code) < 4096
image[0x1000:0x1000+len(code)] = code
for index, size in [(3,len(code)),(4,len(image)-0x2000)]:
    pack_into('<QQ',image,64+56*index+32,size,size)
out = Path('attack-elf/obj/loader')
out.parent.mkdir(exist_ok=True)
out.write_bytes(image)
out.chmod(0o755)
