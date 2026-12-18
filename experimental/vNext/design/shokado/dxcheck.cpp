// Development-only cross-check with Microsoft's own DXIL validator from the Vulkan SDK.
#include <windows.h>
#include <wrl/client.h>
#include <dxc/dxcapi.h>
#include <cstdio>

using Microsoft::WRL::ComPtr;

#define CHECK(call) do { HRESULT hr = (call); if (FAILED(hr)) { \
    std::fprintf(stderr, "%s failed 0x%08lx\n", #call, hr); return 2; \
} } while (false)

int wmain(int argc, wchar_t** argv) {
    if (argc != 4) return 2;
    ComPtr<IDxcUtils> utils;
    ComPtr<IDxcValidator> validator;
    CHECK(DxcCreateInstance(CLSID_DxcUtils, IID_PPV_ARGS(&utils)));
    CHECK(DxcCreateInstance(CLSID_DxcValidator, IID_PPV_ARGS(&validator)));
    int failed = 0;
    for (int i = 1; i < argc; ++i) {
        ComPtr<IDxcBlobEncoding> blob, errors;
        ComPtr<IDxcOperationResult> result;
        CHECK(utils->LoadFile(argv[i], nullptr, &blob));
        CHECK(validator->Validate(blob.Get(), DxcValidatorFlags_Default, &result));
        HRESULT status;
        CHECK(result->GetStatus(&status));
        CHECK(result->GetErrorBuffer(&errors));
        std::printf("%ls validation status 0x%08lx\n", argv[i], status);
        if (errors) std::fwrite(errors->GetBufferPointer(), 1, errors->GetBufferSize(), stdout);
        failed |= FAILED(status);
    }
    return failed;
}
